using Godot;

namespace VoxelGame;

/// <summary>
/// Mouse capture, shared by the free-fly camera and the player so that toggling
/// between them cannot leave the two disagreeing about whether the cursor is
/// grabbed.
/// </summary>
public static class MouseCapture
{
    public static bool Captured { get; private set; }

    public static void Set(bool captured)
    {
        Captured = captured;
        Input.MouseMode = captured ? Input.MouseModeEnum.Captured : Input.MouseModeEnum.Visible;
    }

    /// <summary>
    /// Handles Escape (release) and click-to-recapture. Returns true when the
    /// event was consumed, so callers can skip their own look handling.
    /// </summary>
    public static bool HandleEvent(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventKey { Pressed: true, Echo: false, PhysicalKeycode: Key.Escape } when Captured:
                Set(false);
                return true;

            case InputEventMouseButton { Pressed: true } when !Captured:
                Set(true);
                return true;

            default:
                return false;
        }
    }
}
