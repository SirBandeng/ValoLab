using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Raylib_cs;
using ValoLab.Core;

namespace ValoLab.Audio;

public sealed class MusicTrackInfo
{
    public string FullPath { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public bool IsBuiltIn { get; init; }
}

public sealed class MusicManager : IDisposable
{
    private static readonly string[] SupportedExtensions = { ".mp3", ".wav", ".ogg", ".flac" };

    private readonly SessionConfig _config;
    private readonly List<MusicTrackInfo> _tracks = new();

    private bool _audioReady;
    private bool _musicLoaded;
    private Music _currentMusic;
    private int _trackIndex;
    private bool _disposed;

    public string MusicFolderPath { get; }
    public string BuiltInFolderPath { get; }
    public IReadOnlyList<MusicTrackInfo> Tracks => _tracks;
    public bool IsAudioReady => _audioReady;
    public bool IsPlaying => _audioReady && _musicLoaded && _config.MusicEnabled;
    public float Volume => Math.Clamp(_config.MusicVolume, 0f, 1f);
    public string CurrentTrackName => _tracks.Count > 0 && _trackIndex >= 0 && _trackIndex < _tracks.Count
        ? _tracks[_trackIndex].DisplayName
        : "Tidak ada lagu";
    public int TrackCount => _tracks.Count;
    public int CurrentTrackNumber => _tracks.Count > 0 ? _trackIndex + 1 : 0;

    public MusicManager(SessionConfig config)
    {
        _config = config;
        string baseDir = Directory.GetCurrentDirectory();
        MusicFolderPath = Path.Combine(baseDir, "Assets", "Music");
        BuiltInFolderPath = Path.Combine(MusicFolderPath, "built-in");
    }

    public void Init()
    {
        try
        {
            Directory.CreateDirectory(MusicFolderPath);
            Directory.CreateDirectory(BuiltInFolderPath);

            // Generate lagu bawaan ValoLab sekali saja jika belum ada
            string builtInPath = Path.Combine(BuiltInFolderPath, "ValoLab_LoFi_Focus.wav");
            LofiSynth.EnsureDefaultTrack(builtInPath);
        }
        catch
        {
            // Tetap lanjut bila folder tidak bisa ditulis
        }

        try
        {
            Raylib.InitAudioDevice();
            _audioReady = Raylib.IsAudioDeviceReady();
        }
        catch
        {
            _audioReady = false;
        }

        RefreshPlaylist(preserveCurrent: false);
        if (_tracks.Count > 0)
        {
            int idx = !string.IsNullOrWhiteSpace(_config.SelectedMusicTrack)
                ? _tracks.FindIndex(t => t.DisplayName.Equals(_config.SelectedMusicTrack, StringComparison.OrdinalIgnoreCase))
                : 0;
            LoadTrack(idx >= 0 ? idx : 0, autoPlay: _config.MusicEnabled);
        }
    }

    public void Update()
    {
        if (!_audioReady || !_musicLoaded) return;
        if (_config.MusicEnabled)
            Raylib.UpdateMusicStream(_currentMusic);
    }

    public void TogglePlay()
    {
        if (!_audioReady || _tracks.Count == 0) return;

        _config.MusicEnabled = !_config.MusicEnabled;
        if (!_musicLoaded)
        {
            LoadTrack(_trackIndex, autoPlay: _config.MusicEnabled);
        }
        else if (_config.MusicEnabled)
        {
            Raylib.SetMusicVolume(_currentMusic, Volume);
            if (Raylib.IsMusicStreamPlaying(_currentMusic))
                Raylib.ResumeMusicStream(_currentMusic);
            else
                Raylib.PlayMusicStream(_currentMusic);
        }
        else
        {
            Raylib.PauseMusicStream(_currentMusic);
        }
        _config.Save();
    }

    public void NextTrack()
    {
        if (_tracks.Count == 0) return;
        int next = (_trackIndex + 1) % _tracks.Count;
        LoadTrack(next, autoPlay: true);
    }

    public void PrevTrack()
    {
        if (_tracks.Count == 0) return;
        int prev = (_trackIndex - 1 + _tracks.Count) % _tracks.Count;
        LoadTrack(prev, autoPlay: true);
    }

    public void SetVolume(float volume, bool save = true)
    {
        _config.MusicVolume = MathF.Round(Math.Clamp(volume, 0f, 1f), 2);
        if (_audioReady && _musicLoaded)
            Raylib.SetMusicVolume(_currentMusic, _config.MusicVolume);
        if (save)
            _config.Save();
    }

    public void AdjustVolume(float delta) => SetVolume(Volume + delta);

    public string RefreshPlaylist(bool preserveCurrent = true)
    {
        string prevName = preserveCurrent ? CurrentTrackName : _config.SelectedMusicTrack;
        _tracks.Clear();

        if (Directory.Exists(MusicFolderPath))
        {
            foreach (string file in Directory.GetFiles(MusicFolderPath).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!IsSupportedAudio(file)) continue;
                _tracks.Add(new MusicTrackInfo
                {
                    FullPath = file,
                    DisplayName = CleanDisplayName(file),
                    IsBuiltIn = false
                });
            }
        }

        if (Directory.Exists(BuiltInFolderPath))
        {
            foreach (string file in Directory.GetFiles(BuiltInFolderPath).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!IsSupportedAudio(file)) continue;
                _tracks.Add(new MusicTrackInfo
                {
                    FullPath = file,
                    DisplayName = CleanDisplayName(file),
                    IsBuiltIn = true
                });
            }
        }

        if (_tracks.Count > 0)
        {
            int found = _tracks.FindIndex(t => t.DisplayName.Equals(prevName, StringComparison.OrdinalIgnoreCase));
            _trackIndex = found >= 0 ? found : Math.Clamp(_trackIndex, 0, _tracks.Count - 1);
        }
        else
        {
            _trackIndex = 0;
        }

        return $"Playlist diperbarui ({_tracks.Count} lagu)";
    }

    public (bool ok, string message) UploadTrackWithDialog()
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Upload dialog otomatis hanya tersedia di Windows; salin file ke Assets/Music.");

        string? selected = ShowWindowsOpenAudioDialog();
        if (string.IsNullOrWhiteSpace(selected) || !File.Exists(selected))
            return (false, "");

        string ext = Path.GetExtension(selected);
        if (!SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            return (false, "Format tidak didukung. Pakai .mp3, .wav, .ogg, atau .flac.");

        try
        {
            Directory.CreateDirectory(MusicFolderPath);
            string baseName = Path.GetFileNameWithoutExtension(selected);
            string safeFile = $"{SanitizeFileName(baseName)}{ext.ToLowerInvariant()}";
            string dest = Path.Combine(MusicFolderPath, safeFile);

            int suffix = 1;
            while (File.Exists(dest) && !PathsEqual(dest, selected))
            {
                dest = Path.Combine(MusicFolderPath, $"{SanitizeFileName(baseName)}_{suffix}{ext.ToLowerInvariant()}");
                suffix++;
            }

            if (!PathsEqual(dest, selected))
                File.Copy(selected, dest, overwrite: false);

            RefreshPlaylist(preserveCurrent: false);
            int idx = _tracks.FindIndex(t => PathsEqual(t.FullPath, dest));
            if (idx >= 0)
                LoadTrack(idx, autoPlay: true);

            return (true, $"Lagu ditambahkan: {CleanDisplayName(dest)}");
        }
        catch (Exception ex)
        {
            return (false, $"Gagal salin lagu: {ex.Message}");
        }
    }

    public void OpenMusicFolder()
    {
        try
        {
            Directory.CreateDirectory(MusicFolderPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{MusicFolderPath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            // Abaikan bila gagal membuka explorer
        }
    }

    private void LoadTrack(int idx, bool autoPlay)
    {
        if (!_audioReady || idx < 0 || idx >= _tracks.Count) return;

        UnloadCurrentMusic();

        var track = _tracks[idx];
        try
        {
            Music loaded = Raylib.LoadMusicStream(track.FullPath.Replace('\\', '/'));
            if (loaded.FrameCount == 0)
                return;

            loaded.Looping = true;
            _currentMusic = loaded;
            _musicLoaded = true;
            _trackIndex = idx;
            _config.SelectedMusicTrack = track.DisplayName;
            _config.MusicEnabled = autoPlay;

            Raylib.SetMusicVolume(_currentMusic, Volume);
            if (autoPlay)
                Raylib.PlayMusicStream(_currentMusic);

            _config.Save();
        }
        catch
        {
            _musicLoaded = false;
        }
    }

    private void UnloadCurrentMusic()
    {
        if (_musicLoaded)
        {
            try
            {
                Raylib.StopMusicStream(_currentMusic);
                Raylib.UnloadMusicStream(_currentMusic);
            }
            catch
            {
                // Abaikan error saat cleanup
            }
            _musicLoaded = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnloadCurrentMusic();
        if (_audioReady)
        {
            try { Raylib.CloseAudioDevice(); } catch { }
            _audioReady = false;
        }
    }

    private static bool IsSupportedAudio(string path)
        => SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string CleanDisplayName(string path)
        => Path.GetFileNameWithoutExtension(path).Replace('_', ' ').Trim();

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "custom_track" : cleaned;
    }

    private static bool PathsEqual(string a, string b)
        => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    // -------------------------------------------------------------------------
    // Native Windows Open File Dialog (comdlg32.dll, tanpa package tambahan)
    // -------------------------------------------------------------------------

    private static string? ShowWindowsOpenAudioDialog()
    {
        const int maxPath = 512;
        IntPtr fileBuf = Marshal.AllocHGlobal(maxPath * 2);
        try
        {
            for (int i = 0; i < maxPath * 2; i++)
                Marshal.WriteByte(fileBuf, i, 0);

            var ofn = new OPENFILENAME
            {
                lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                hwndOwner = IntPtr.Zero,
                lpstrFilter = "Audio Files (*.mp3;*.wav;*.ogg;*.flac)\0*.mp3;*.wav;*.ogg;*.flac\0All Files (*.*)\0*.*\0\0",
                lpstrFile = fileBuf,
                nMaxFile = maxPath,
                lpstrTitle = "Pilih Lagu untuk ValoLab",
                Flags = 0x00080000 | 0x00001000 | 0x00000800 // OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST
            };

            if (GetOpenFileNameW(ref ofn))
                return Marshal.PtrToStringUni(fileBuf);

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(fileBuf);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAME
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpstrFilter;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrFileTitle;
        public int nMaxFileTitle;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrInitialDir;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAME ofn);
}
