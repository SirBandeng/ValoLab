using Raylib_cs;
using ValoLab.Arena;
using ValoLab.Audio;
using ValoLab.Core;
using ValoLab.Data;
using ValoLab.Ui;

namespace ValoLab;

internal static class Program
{
    private const string WindowTitle = "ValoLab - Aim & Readiness Companion";

    private static void Main()
    {
        var config = SessionConfig.Load();
        var db = new ValoLabDb("valolab.db");
        db.InitializeAndMigrate("calibration_history.json");

        Raylib.SetConfigFlags(ConfigFlags.Msaa4xHint | ConfigFlags.ResizableWindow);
        Raylib.InitWindow(1280, 720, WindowTitle);
        Raylib.SetWindowMinSize(1120, 680);
        Raylib.SetExitKey(KeyboardKey.Null);
        Raylib.SetTargetFPS(300);

        UiFonts.Init();

        using var music = new MusicManager(config);
        music.Init();

        using var rawInput = new Win32RawInput();
        rawInput.Attach(WindowTitle);

        var arena = new TrainingArena(config, rawInput, db, music);

        while (!Raylib.WindowShouldClose())
        {
            float dt = Raylib.GetFrameTime();
            arena.UpdateAndRender(dt);
        }

        rawInput.Dispose();
        Raylib.EnableCursor();
        music.Dispose();
        UiFonts.Unload();
        Raylib.CloseWindow();
    }
}