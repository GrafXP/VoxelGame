using Godot;

namespace VoxelGame;

/// <summary>
/// Free-fly debug camera: mouse-look with capture, WASD on the horizontal
/// plane, Space/Ctrl vertically, Shift to sprint.
///
/// Keys are polled physically rather than through the input map on purpose —
/// phase 0 should not need project settings to exist. The real player
/// controller in phase 5 gets proper named actions.
/// </summary>
public partial class DebugFlyCamera : Camera3D
{
    [Export] public float MoveSpeed { get; set; } = 8.0f;
    [Export] public float SprintMultiplier { get; set; } = 5.0f;
    [Export] public float MouseSensitivity { get; set; } = 0.0025f;

    private const float PitchLimit = Mathf.Pi / 2.0f - 0.01f;

    private float _yaw;
    private float _pitch;
    private bool _mouseCaptured;

    public override void _Ready()
    {
        Vector3 euler = Rotation;
        _yaw = euler.Y;
        _pitch = euler.X;

        // A screenshot or flythrough run is unattended, so it must not seize the
        // real cursor — and the flythrough drives this camera itself.
        if (!Screenshot.Requested(out _) && !Flythrough.Requested(out _))
        {
            SetMouseCaptured(true);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventMouseMotion motion when _mouseCaptured:
                _yaw -= motion.Relative.X * MouseSensitivity;
                _pitch = Mathf.Clamp(_pitch - motion.Relative.Y * MouseSensitivity, -PitchLimit, PitchLimit);
                Rotation = new Vector3(_pitch, _yaw, 0.0f);
                break;

            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }:
                SetMouseCaptured(false);
                break;

            case InputEventMouseButton { Pressed: true } when !_mouseCaptured:
                SetMouseCaptured(true);
                break;
        }
    }

    public override void _Process(double delta)
    {
        Basis basis = GlobalTransform.Basis;
        var direction = Vector3.Zero;

        if (Input.IsPhysicalKeyPressed(Key.W)) direction -= basis.Z;
        if (Input.IsPhysicalKeyPressed(Key.S)) direction += basis.Z;
        if (Input.IsPhysicalKeyPressed(Key.A)) direction -= basis.X;
        if (Input.IsPhysicalKeyPressed(Key.D)) direction += basis.X;
        if (Input.IsPhysicalKeyPressed(Key.Space)) direction += Vector3.Up;
        if (Input.IsPhysicalKeyPressed(Key.Ctrl)) direction -= Vector3.Up;

        if (direction == Vector3.Zero) return;

        float speed = MoveSpeed * (Input.IsPhysicalKeyPressed(Key.Shift) ? SprintMultiplier : 1.0f);
        GlobalPosition += direction.Normalized() * speed * (float)delta;
    }

    private void SetMouseCaptured(bool captured)
    {
        _mouseCaptured = captured;
        Input.MouseMode = captured ? Input.MouseModeEnum.Captured : Input.MouseModeEnum.Visible;
    }
}
