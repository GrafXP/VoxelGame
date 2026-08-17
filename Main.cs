using Godot;
using System.Runtime.InteropServices;

namespace VoxelGame;

/// <summary>
/// Phase 0 root node. Its only job is to prove the C# toolchain round-trips:
/// if these lines appear in the Godot output panel, the editor compiled the
/// assembly, loaded it, and dispatched a lifecycle callback into it.
/// </summary>
public partial class Main : Node3D
{
    public override void _Ready()
    {
        GD.Print("=== VoxelGame — phase 0 ===");
        GD.Print($"  Godot   : {Engine.GetVersionInfo()["string"]}");
        GD.Print($"  Runtime : {RuntimeInformation.FrameworkDescription}");
        GD.Print($"  Arch    : {RuntimeInformation.ProcessArchitecture}");
        GD.Print($"  CPUs    : {System.Environment.ProcessorCount}");
        GD.Print("  WASD + mouse to fly, Space/Ctrl up/down, Shift sprint, Esc releases mouse.");
    }
}
