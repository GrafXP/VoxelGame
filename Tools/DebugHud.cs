using System;
using System.Diagnostics;
using System.Text;
using Godot;

namespace VoxelGame;

/// <summary>
/// Live on-screen diagnostics for the systems that decide whether the world is
/// healthy. Visible during interactive play, toggled with F3, and hidden from
/// unattended captures unless <c>--hud</c> is present.
/// </summary>
public partial class DebugHud : CanvasLayer
{
    private const double RefreshSeconds = 0.20;

    private readonly StringBuilder _text = new(768);

    private ChunkManager _world = null!;
    private PlayerController? _player;
    private DayCycle? _day;
    private CloudLayer? _clouds;
    private Label _label = null!;
    private PanelContainer _settings = null!;
    private SpinBox _viewDistance = null!;
    private SpinBox _generationDistance = null!;
    private OptionButton _meshStyle = null!;
    private bool _syncingDistances;
    private bool _syncingMeshStyle;
    private bool _hudVisible;
    private double _untilRefresh;

    public static DebugHud Install(
        Node root,
        ChunkManager world,
        PlayerController? player,
        DayCycle? day,
        CloudLayer? clouds)
    {
        var hud = new DebugHud
        {
            Name = "DebugHud",
            Layer = 100,
            _world = world,
            _player = player,
            _day = day,
            _clouds = clouds,
        };

        root.AddChild(hud);
        return hud;
    }

    public override void _Ready()
    {
        _label = new Label
        {
            Name = "Readout",
            Position = new Vector2(12f, 10f),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };

        // A dark outline remains readable against snow, cloud and night without a
        // large opaque rectangle covering the world the HUD is meant to diagnose.
        _label.AddThemeFontSizeOverride("font_size", 15);
        _label.AddThemeColorOverride("font_color", new Color(0.92f, 0.96f, 1f));
        _label.AddThemeColorOverride("font_outline_color", new Color(0.02f, 0.025f, 0.035f, 0.95f));
        _label.AddThemeConstantOverride("outline_size", 5);
        AddChild(_label);

        _settings = BuildDistanceSettings();
        AddChild(_settings);

        SetHudVisible(!CommandLine.Unattended || CommandLine.HasFlag(CommandLine.DebugHudFlag));
        Refresh();
    }

    public override void _Process(double delta)
    {
        if (!_hudVisible) return;

        _untilRefresh -= delta;
        if (_untilRefresh > 0.0) return;

        _untilRefresh = RefreshSeconds;
        Refresh();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.PhysicalKeycode != Key.F3 && key.Keycode != Key.F3) return;

        SetHudVisible(!_hudVisible);
        _untilRefresh = 0.0;
        GetViewport().SetInputAsHandled();
    }

    private PanelContainer BuildDistanceSettings()
    {
        var panel = new PanelContainer
        {
            Name = "StreamingSettings",
            AnchorLeft = 1f,
            AnchorRight = 1f,
            OffsetLeft = -302f,
            OffsetTop = 10f,
            OffsetRight = -12f,
            OffsetBottom = 194f,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.025f, 0.035f, 0.055f, 0.88f),
            BorderColor = new Color(0.25f, 0.36f, 0.52f, 0.9f),
            BorderWidthLeft = 1,
            BorderWidthTop = 1,
            BorderWidthRight = 1,
            BorderWidthBottom = 1,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 12f,
            ContentMarginTop = 8f,
            ContentMarginRight = 12f,
            ContentMarginBottom = 8f,
        });

        var rows = new VBoxContainer();
        rows.AddThemeConstantOverride("separation", 6);
        panel.AddChild(rows);

        var title = new Label
        {
            Text = "WORLD DISPLAY",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        title.AddThemeFontSizeOverride("font_size", 14);
        title.AddThemeColorOverride("font_color", new Color(0.80f, 0.88f, 1f));
        rows.AddChild(title);

        var grid = new GridContainer { Columns = 2 };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 5);
        rows.AddChild(grid);

        grid.AddChild(new Label { Text = "Mesh", MouseFilter = Control.MouseFilterEnum.Ignore });
        _meshStyle = new OptionButton
        {
            CustomMinimumSize = new Vector2(160f, 30f),
            TooltipText = "Regenerate loaded terrain with a different mesher. Shortcut: M",
        };
        foreach (TerrainMeshStyle style in TerrainMeshStyles.All)
        {
            _meshStyle.AddItem(style.DisplayName(), (int)style);
        }
        _meshStyle.Select((int)_world.MeshStyle);
        grid.AddChild(_meshStyle);

        grid.AddChild(new Label { Text = "View", MouseFilter = Control.MouseFilterEnum.Ignore });
        _viewDistance = CreateDistanceBox(
            VoxelConstants.MinViewDistanceChunks,
            _world.ViewDistanceChunks,
            "Visible meshes, fog and shadows");
        grid.AddChild(_viewDistance);

        grid.AddChild(new Label { Text = "Generation", MouseFilter = Control.MouseFilterEnum.Ignore });
        _generationDistance = CreateDistanceBox(
            VoxelConstants.MinGenerationDistanceChunks,
            _world.GenerationDistanceChunks,
            "Generated and cached terrain; never below view");
        grid.AddChild(_generationDistance);

        var hint = new Label
        {
            Text = "M remeshes terrain  ·  Esc releases cursor",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        hint.AddThemeFontSizeOverride("font_size", 12);
        hint.AddThemeColorOverride("font_color", new Color(0.66f, 0.72f, 0.82f));
        rows.AddChild(hint);

        _meshStyle.ItemSelected += OnMeshStyleSelected;
        _viewDistance.ValueChanged += OnViewDistanceChanged;
        _generationDistance.ValueChanged += OnGenerationDistanceChanged;
        return panel;
    }

    private static SpinBox CreateDistanceBox(double minimum, double value, string tooltip) => new()
    {
        CustomMinimumSize = new Vector2(132f, 30f),
        MinValue = minimum,
        MaxValue = VoxelConstants.MaxStreamingDistanceChunks,
        Step = 1.0,
        Value = value,
        Rounded = true,
        AllowGreater = false,
        AllowLesser = false,
        Suffix = " chunks",
        TooltipText = tooltip,
    };

    private void OnMeshStyleSelected(long index)
    {
        if (_syncingMeshStyle) return;
        _world.SetMeshStyle((TerrainMeshStyle)_meshStyle.GetItemId((int)index));
        _untilRefresh = 0.0;
    }

    private void OnViewDistanceChanged(double value)
    {
        if (_syncingDistances) return;

        int view = (int)Math.Round(value);
        ApplyStreamingDistances(view, Math.Max(_world.GenerationDistanceChunks, view));
    }

    private void OnGenerationDistanceChanged(double value)
    {
        if (_syncingDistances) return;

        int generation = (int)Math.Round(value);
        ApplyStreamingDistances(Math.Min(_world.ViewDistanceChunks, generation), generation);
    }

    private void ApplyStreamingDistances(int view, int generation)
    {
        _world.SetStreamingDistances(view, generation);
        _day?.SetViewDistanceChunks(_world.ViewDistanceChunks);

        _syncingDistances = true;
        _viewDistance.Value = _world.ViewDistanceChunks;
        _generationDistance.Value = _world.GenerationDistanceChunks;
        _syncingDistances = false;
        _untilRefresh = 0.0;
    }

    private void SetHudVisible(bool visible)
    {
        _hudVisible = visible;
        _label.Visible = visible;
        _settings.Visible = visible;
    }

    private void Refresh()
    {
        Camera3D? camera = GetViewport().GetCamera3D();
        Vector3 position = camera?.GlobalPosition ?? Vector3.Zero;
        ChunkKey chunk = Coords.WorldToChunk(
            Coords.WorldPosToVoxelAxis(position.X),
            Coords.WorldPosToVoxelAxis(position.Y),
            Coords.WorldPosToVoxelAxis(position.Z));

        double fps = Engine.GetFramesPerSecond();
        double frameMs = fps > 0 ? 1000.0 / fps : 0.0;
        string cameraMode = _player?.Camera.Current == true ? "PLAYER" : "FREECAM";

        if (_meshStyle.Selected != (int)_world.MeshStyle)
        {
            _syncingMeshStyle = true;
            _meshStyle.Select((int)_world.MeshStyle);
            _syncingMeshStyle = false;
        }

        _text.Clear();
        _text.Append("VOXELGAME  |  F3 HUD  ·  F camera  ·  M mesh  ·  Esc cursor\n");
        _text.Append($"{fps,3} fps  {frameMs,5:F1} ms  |  {cameraMode}  |  chunk {chunk}\n");
        _text.Append($"pos {position.X,7:F1}  {position.Y,6:F1}  {position.Z,7:F1} m");

        if (_player is not null)
        {
            Vector3 velocity = _player.Velocity;
            _text.Append($"  |  vel {velocity.Length(),4:F1} m/s  ");
            _text.Append(_player.Submerged ? "WATER" : _player.IsOnFloor() ? "FLOOR" : "AIR");
            _text.Append('\n');
            _text.Append($"player  active {YesNo(_player.Active)}  steps {_player.StepsTaken}  ");
            _text.Append($"blocked {_player.BlockedTicks}  jumps {_player.JumpsMade}\n");
        }
        else
        {
            _text.Append('\n');
        }

        if (_day is not null)
        {
            _text.Append($"day {Clock(_day.Phase)}  phase {SunPath.Wrap(_day.Phase):F3}  ");
            _text.Append($"sun {SunPath.Elevation(_day.Phase):+0.00;-0.00;0.00}  ");
            _text.Append($"wetness {_day.Wetness:F2}");
            if (_day.Paused) _text.Append("  PAUSED");
            _text.Append('\n');
        }

        _text.Append($"world   {_world.MeshStyle.DisplayName()}  |  {_world.LoadedColumns} columns  {_world.LoadedChunks} chunks  ");
        _text.Append($"{_world.MeshNodes} chunks/{_world.MeshInstances} mesh instances  ");
        _text.Append($"jobs {_world.PendingJobs}+{_world.PendingResults}\n");
        _text.Append($"stream  {_world.ViewDistanceChunks} view / {_world.GenerationDistanceChunks} generate / ");
        _text.Append($"{_world.EvictionDistanceChunks} evict chunks  ");
        _text.Append($"({_world.ViewDistanceChunks * VoxelConstants.ChunkWorldSize:F0}/");
        _text.Append($"{_world.GenerationDistanceChunks * VoxelConstants.ChunkWorldSize:F0} m)\n");
        _text.Append($"quads   {_world.OpaqueQuads} opaque + {_world.FluidQuads} water + ");
        _text.Append($"{_world.FoliageQuads} foliage\n");
        _text.Append($"upload  {_world.TotalUploads} made - {_world.TotalEvictions} freed = ");
        _text.Append($"{_world.TotalUploads - _world.TotalEvictions} live\n");

        double colliderMean = _world.TotalColliderBuilds > 0
            ? _world.TotalColliderMs / _world.TotalColliderBuilds
            : 0.0;
        _text.Append($"physics {_world.Colliders} bodies + {_world.PendingColliders} pending  ");
        _text.Append($"{_world.TotalColliderBuilds} builds  {colliderMean:F2}/{_world.WorstColliderMs:F2} ms mean/worst\n");

        if (_clouds is not null)
        {
            double cloudMean = _clouds.TotalTileBuilds > 0
                ? _clouds.TotalTileMs / _clouds.TotalTileBuilds
                : 0.0;
            _text.Append($"clouds  {_clouds.Tiles} tiles + {_clouds.PendingTiles} pending  ");
            _text.Append($"{_clouds.Quads} quads  {cloudMean:F2}/{_clouds.WorstTileMs:F2} ms mean/worst\n");
        }

        using Process process = Process.GetCurrentProcess();
        _text.Append($"memory  {Megabytes(GC.GetTotalMemory(false)):F1} MB managed  ");
        _text.Append($"{Megabytes(process.WorkingSet64):F1} MB resident");

        _label.Text = _text.ToString();
    }

    private static string Clock(float phase)
    {
        int minutes = (int)MathF.Floor(SunPath.Wrap(phase) * 24f * 60f) % (24 * 60);
        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static double Megabytes(long bytes) => bytes / (1024.0 * 1024.0);
}
