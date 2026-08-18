using Godot;

namespace VoxelGame;

/// <summary>
/// Blocky rain (PLAN.md phase 5.1): a <see cref="GpuParticles3D"/> emitter that
/// follows the camera and draws each drop as a small elongated box, so the
/// weather is made of the same cubes the world is.
///
/// Three Godot 4.7.1 specifics are load-bearing here, and each of them fails in a
/// way that looks like something else entirely — see the comments at each site:
/// <see cref="GpuParticles3D.LocalCoords"/> must be off, the visibility AABB must
/// be set by hand, and the lifetime has to match the distance a drop actually
/// travels.
/// </summary>
public partial class Rain : Node3D
{
    private GpuParticles3D _particles = null!;
    private StandardMaterial3D _dropMaterial = null!;
    private ChunkManager? _world;
    private CloudLayer? _clouds;
    private bool _wasEmitting;
    private long _wetSamples;
    private long _rainingSamples;
    private double _coverSum;

    public bool Emitting => _particles.Emitting;

    /// <summary>
    /// How much of the ground actually got rain while the weather was wet — the
    /// number the "only under clouds" gate lives or dies by. Sampled along whatever
    /// path a debug tool drives, so it is measured against the real deck rather than
    /// against the noise field in isolation.
    /// </summary>
    public string Summary() =>
        _wetSamples == 0
            ? "never wet enough to rain"
            : $"wet for {_wetSamples} frames, raining on {100.0 * _rainingSamples / _wetSamples:F0}% of them, "
              + $"mean cover {_coverSum / _wetSamples:F2}";

    public static Rain Install(Node3D root, ChunkManager? world, CloudLayer? clouds)
    {
        var rain = new Rain { Name = "Rain", _world = world, _clouds = clouds };
        root.AddChild(rain);
        return rain;
    }

    public override void _Ready()
    {
        float half = VoxelConstants.RainBoxMeters * 0.5f;

        _dropMaterial = new StandardMaterial3D
        {
            // Unshaded: a raindrop is a highlight, not a surface. Lighting 6,000
            // boxes would also mean 6,000 objects in the light loop for something
            // two pixels wide.
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(0.70f, 0.78f, 0.92f, 0.45f),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        };

        var drop = new BoxMesh
        {
            Size = new Vector3(
                VoxelConstants.RainDropWidthMeters,
                VoxelConstants.RainDropLengthMeters,
                VoxelConstants.RainDropWidthMeters),
            Material = _dropMaterial,
        };

        var process = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,

            // A flat sheet at the top rather than a filled volume. With a constant
            // fall speed that gives an even curtain all the way down; a filled box
            // gives a burst that thins out as it falls.
            EmissionBoxExtents = new Vector3(half, 0.25f, half),

            Direction = Vector3.Down,
            Spread = 0f,
            InitialVelocityMin = VoxelConstants.RainFallSpeed,
            InitialVelocityMax = VoxelConstants.RainFallSpeed,

            // No acceleration. Over 24 m gravity is a rounding error on a drop's
            // speed, and a constant velocity is what makes the lifetime below
            // exact rather than approximate.
            Gravity = Vector3.Zero,
        };

        _particles = new GpuParticles3D
        {
            Name = "Drops",
            Amount = VoxelConstants.RainParticles,
            Lifetime = VoxelConstants.RainDropLifetime,
            ProcessMaterial = process,
            DrawPass1 = drop,
            Emitting = false,

            // Preprocess fills the column on restart, so rain starts as weather
            // already underway rather than as a sheet descending from 14 m up.
            Preprocess = VoxelConstants.RainDropLifetime,

            // MUST be false. With local coordinates on, particles already in
            // flight are transformed with the emitter, so the rain travels with
            // the player instead of falling past them — it reads as the world
            // moving, not the weather.
            LocalCoords = false,

            // MUST be set by hand. The editor's "generate visibility AABB" button
            // has no code equivalent, and the default box is derived from the
            // emitter node alone — so the whole system is culled the moment you
            // look up, which is the one direction you look in the rain.
            VisibilityAabb = new Aabb(
                new Vector3(-half - 1f, -VoxelConstants.RainTopMeters - VoxelConstants.RainBottomMeters - 1f, -half - 1f),
                new Vector3(2f * half + 2f, VoxelConstants.RainTopMeters + VoxelConstants.RainBottomMeters + 2f, 2f * half + 2f)),
        };

        AddChild(_particles);
    }

    /// <summary>
    /// Follows the camera and decides whether it is raining here, this frame.
    ///
    /// Three gates, and they are deliberately different in kind. Wetness is
    /// <i>weather</i> — is it raining anywhere. Sky above is <i>shelter</i> — one
    /// heightmap lookup, which is what keeps rain out of the caves phase 5.2 digs.
    /// Cloud cover is <i>place</i> — rain falls under the cloud that is causing it
    /// and nowhere else, so a shower drifts across the world with its deck.
    ///
    /// <paramref name="skyLight"/> dims the drops after dark: they are unshaded, so
    /// nothing else would.
    /// </summary>
    public void Update(float wetness, float skyLight)
    {
        Camera3D? camera = GetViewport().GetCamera3D();
        if (camera is null) return;

        Vector3 eye = camera.GlobalPosition;
        GlobalPosition = eye + new Vector3(0f, VoxelConstants.RainTopMeters, 0f);

        bool wet = wetness > VoxelConstants.RainMinWetness && HasSkyAbove(eye);

        // Cover is sampled whenever the weather is wet, not only while emitting, so
        // the statistic covers the dry gaps between showers too.
        float cover = wet ? _clouds?.RainCoverAt(eye) ?? 1f : 0f;
        if (wet)
        {
            _wetSamples++;
            _coverSum += cover;
            if (cover > 0f) _rainingSamples++;
        }

        bool shouldEmit = wet;
        if (shouldEmit != _wasEmitting)
        {
            _wasEmitting = shouldEmit;
            _particles.Emitting = shouldEmit;

            // Restart is what applies Preprocess; simply flipping Emitting resumes
            // an empty system and the first second of a storm is a drizzle.
            if (shouldEmit) _particles.Restart();
        }

        if (!shouldEmit) return;

        // AmountRatio rather than Amount or Emitting, because it is the only one of
        // the three that does not restart the system — and cloud cover changes every
        // few steps as a deck edge passes overhead.
        _particles.AmountRatio = cover;

        float alpha = 0.15f + 0.35f * Mathf.Min(1f, wetness * 1.5f);
        _dropMaterial.AlbedoColor = new Color(0.70f, 0.78f, 0.92f, alpha * Mathf.Max(0.25f, skyLight));
    }

    /// <summary>
    /// One heightmap lookup per frame, against the camera. This is what keeps rain
    /// out of the caves phase 5.2 is about to dig, and it is deliberately not a
    /// per-particle test — 6,000 raycasts a frame to answer a question that only
    /// changes when the player walks indoors.
    /// </summary>
    private bool HasSkyAbove(Vector3 eye)
    {
        if (_world is null) return true;
        return !_world.VoxelAt(eye).IsFluid()
            && eye.Y >= _world.SurfaceHeightMeters(eye.X, eye.Z) - 0.5f;
    }
}
