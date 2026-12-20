using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ValoLab.Calibration;

namespace ValoLab.Data;

public static class DeathCauses
{
    public static readonly string[] All =
    {
        "Bad Aim",
        "Gerak Saat Nembak",
        "Ego Peek",
        "Kurang Info",
        "Kena Utility"
    };
}

public sealed class ReadinessRecord
{
    public long Id { get; set; }
    public string DateLocal { get; set; } = "";
    public string TimestampLocal { get; set; } = "";
    public double SensUsed { get; set; }
    public double EffectiveDpi { get; set; }
    public int MoodScore { get; set; }
    public int HandFeelCode { get; set; } // 1=Rileks, 2=Normal, 3=Tegang/Dingin/Capek
    public double SleepHours { get; set; }
    public double MicroScore { get; set; }
    public double WideScore { get; set; }
    public double TrackScore { get; set; }
    public double CompositeScore { get; set; }
    public double AvgOvershoot { get; set; }
    public double AvgTtkMs { get; set; }
    public double AvgMicroCorrMs { get; set; }
    public double JitterRms { get; set; }
    public string StatusCode { get; set; } = "GREEN"; // GREEN | YELLOW | RED
    public string BaselineSource { get; set; } = "FIRST";
    public string DiagnosisText { get; set; } = "";
    public string WarmupRecipe { get; set; } = "";
}

public sealed class MatchLogRecord
{
    public long Id { get; set; }
    public string DateLocal { get; set; } = "";
    public string TimestampLocal { get; set; } = "";
    public string Result { get; set; } = "WIN"; // WIN | LOSS | DRAW
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public double HsPct { get; set; }
    public int MoodScore { get; set; }
    public double SensUsed { get; set; }
    public string DeathCause { get; set; } = "Bad Aim";
    public string Note { get; set; } = "";
    public long? ReadinessId { get; set; }

    public double KdRatio => Deaths > 0 ? (double)Kills / Deaths : Kills;
}

public sealed class MovementSessionRecord
{
    public long Id { get; set; }
    public string DateLocal { get; set; } = "";
    public string TimestampLocal { get; set; } = "";
    public string DrillMode { get; set; } = "DeadzoneRhythm";
    public double DistanceM { get; set; }
    public double DurationSec { get; set; }
    public int TotalShots { get; set; }
    public int Hits { get; set; }
    public int CleanShots { get; set; }
    public int EarlyShots { get; set; }
    public int LateShots { get; set; }
    public int OverBurstShots { get; set; }
    public double AccuracyPct { get; set; }
    public double CleanPct { get; set; }
    public double AvgSpeedMps { get; set; }
    public double AvgStationaryMs { get; set; }
    public double AvgFlipDeadzoneMs { get; set; }
    public double CompositeScore { get; set; }
    public double SensUsed { get; set; }
    public double EffectiveDpi { get; set; }
}

public sealed class GamesenseQuizRecord
{
    public long Id { get; set; }
    public string DateLocal { get; set; } = "";
    public string TimestampLocal { get; set; } = "";
    public string CategoryFilter { get; set; } = "All";
    public int TotalQuestions { get; set; }
    public int CorrectCount { get; set; }
    public double AccuracyPct { get; set; }
    public double AvgDecisionMs { get; set; }
    public string WeakestCategory { get; set; } = "";
    public string AnswersJson { get; set; } = "[]";
}

public sealed class ReplayReviewRecord
{
    public long Id { get; set; }
    public string DateLocal { get; set; } = "";
    public string TimestampLocal { get; set; } = "";
    public string MapName { get; set; } = "Ascent";
    public string RoundLabel { get; set; } = "R01";
    public string MatchResult { get; set; } = "LOSS"; // WIN | LOSS | DRAW
    public string DeathCause { get; set; } = "Ego Peek";
    public int ChecksPassed { get; set; }
    public int ChecksTotal { get; set; } = 6;
    public int ChecksMask { get; set; }
    public string LessonNote { get; set; } = "";
    public long? MatchLogId { get; set; }
}

public sealed class ValoLabDb
{
    public string DbPath { get; }
    public int MigratedCalibrationCount { get; private set; }

    public ValoLabDb(string dbPath = "valolab.db")
    {
        DbPath = dbPath;
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection($"Data Source={DbPath}");
        conn.Open();
        return conn;
    }

    public void InitializeAndMigrate(string legacyCalibrationJson = "calibration_history.json")
    {
        using (var conn = OpenConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS calibration_sessions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    dedupe_key TEXT NOT NULL UNIQUE,
                    date_local TEXT NOT NULL,
                    timestamp_local TEXT NOT NULL,
                    session_index INTEGER NOT NULL,
                    mood_score INTEGER NOT NULL,
                    hand_feel_code INTEGER NOT NULL,
                    display_mode TEXT NOT NULL,
                    effective_dpi REAL NOT NULL,
                    record_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS readiness_checks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    date_local TEXT NOT NULL,
                    timestamp_local TEXT NOT NULL,
                    sens_used REAL NOT NULL,
                    effective_dpi REAL NOT NULL,
                    mood_score INTEGER NOT NULL,
                    hand_feel_code INTEGER NOT NULL,
                    sleep_hours REAL NOT NULL,
                    micro_score REAL NOT NULL,
                    wide_score REAL NOT NULL,
                    track_score REAL NOT NULL,
                    composite_score REAL NOT NULL,
                    avg_overshoot REAL NOT NULL,
                    avg_ttk_ms REAL NOT NULL,
                    avg_micro_corr_ms REAL NOT NULL,
                    jitter_rms REAL NOT NULL,
                    status_code TEXT NOT NULL,
                    baseline_source TEXT NOT NULL,
                    diagnosis_text TEXT NOT NULL,
                    warmup_recipe TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS match_logs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    date_local TEXT NOT NULL,
                    timestamp_local TEXT NOT NULL,
                    result TEXT NOT NULL,
                    kills INTEGER NOT NULL,
                    deaths INTEGER NOT NULL,
                    assists INTEGER NOT NULL,
                    hs_pct REAL NOT NULL,
                    mood_score INTEGER NOT NULL,
                    sens_used REAL NOT NULL,
                    death_cause TEXT NOT NULL,
                    note TEXT NOT NULL,
                    readiness_id INTEGER NULL
                );

                CREATE TABLE IF NOT EXISTS movement_sessions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    date_local TEXT NOT NULL,
                    timestamp_local TEXT NOT NULL,
                    drill_mode TEXT NOT NULL,
                    distance_m REAL NOT NULL,
                    duration_sec REAL NOT NULL,
                    total_shots INTEGER NOT NULL,
                    hits INTEGER NOT NULL,
                    clean_shots INTEGER NOT NULL,
                    early_shots INTEGER NOT NULL,
                    late_shots INTEGER NOT NULL,
                    overburst_shots INTEGER NOT NULL,
                    accuracy_pct REAL NOT NULL,
                    clean_pct REAL NOT NULL,
                    avg_speed_mps REAL NOT NULL,
                    avg_stationary_ms REAL NOT NULL,
                    avg_flip_deadzone_ms REAL NOT NULL,
                    composite_score REAL NOT NULL,
                    sens_used REAL NOT NULL,
                    effective_dpi REAL NOT NULL
                );

                CREATE TABLE IF NOT EXISTS gamesense_quiz_sessions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    date_local TEXT NOT NULL,
                    timestamp_local TEXT NOT NULL,
                    category_filter TEXT NOT NULL,
                    total_questions INTEGER NOT NULL,
                    correct_count INTEGER NOT NULL,
                    accuracy_pct REAL NOT NULL,
                    avg_decision_ms REAL NOT NULL,
                    weakest_category TEXT NOT NULL,
                    answers_json TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS replay_reviews (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    date_local TEXT NOT NULL,
                    timestamp_local TEXT NOT NULL,
                    map_name TEXT NOT NULL,
                    round_label TEXT NOT NULL,
                    match_result TEXT NOT NULL,
                    death_cause TEXT NOT NULL,
                    checks_passed INTEGER NOT NULL,
                    checks_total INTEGER NOT NULL,
                    checks_mask INTEGER NOT NULL,
                    lesson_note TEXT NOT NULL,
                    match_log_id INTEGER NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        MigratedCalibrationCount = MigrateLegacyCalibrationJson(legacyCalibrationJson);
    }

    private int MigrateLegacyCalibrationJson(string path)
    {
        if (!File.Exists(path)) return 0;

        try
        {
            string json = File.ReadAllText(path);
            var list = JsonSerializer.Deserialize<List<CalibrationDayRecord>>(json);
            if (list == null || list.Count == 0) return 0;

            int inserted = 0;
            foreach (var rec in list)
            {
                if (InsertCalibrationSession(rec))
                    inserted++;
            }
            return inserted;
        }
        catch
        {
            return 0;
        }
    }

    public bool InsertCalibrationSession(CalibrationDayRecord rec)
    {
        string dedupe = $"{rec.TimestampLocal}|#{rec.SessionIndex}";
        string payload = JsonSerializer.Serialize(rec);

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO calibration_sessions
                (dedupe_key, date_local, timestamp_local, session_index, mood_score, hand_feel_code, display_mode, effective_dpi, record_json)
            VALUES
                ($dedupe, $date, $ts, $idx, $mood, $hand, $mode, $dpi, $json);
            """;
        cmd.Parameters.AddWithValue("$dedupe", dedupe);
        cmd.Parameters.AddWithValue("$date", rec.DateLocal ?? "");
        cmd.Parameters.AddWithValue("$ts", rec.TimestampLocal ?? "");
        cmd.Parameters.AddWithValue("$idx", rec.SessionIndex);
        cmd.Parameters.AddWithValue("$mood", rec.MoodScore);
        cmd.Parameters.AddWithValue("$hand", rec.HandFeelCode);
        cmd.Parameters.AddWithValue("$mode", rec.DisplayMode ?? "Windowed");
        cmd.Parameters.AddWithValue("$dpi", rec.EffectiveDpi);
        cmd.Parameters.AddWithValue("$json", payload);
        return cmd.ExecuteNonQuery() > 0;
    }

    public List<CalibrationDayRecord> GetCalibrationSessions()
    {
        var list = new List<CalibrationDayRecord>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT record_json FROM calibration_sessions ORDER BY id ASC;";

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            try
            {
                string json = reader.GetString(0);
                var rec = JsonSerializer.Deserialize<CalibrationDayRecord>(json);
                if (rec != null) list.Add(rec);
            }
            catch
            {
                // Lewati baris yang gagal deserialize
            }
        }
        return list;
    }

    public int GetCalibrationDistinctDays(List<CalibrationDayRecord>? cached = null)
    {
        var list = cached ?? GetCalibrationSessions();
        return list
            .Select(s => s.DateLocal)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct()
            .Count();
    }

    public List<AnchorAggregateRow> BuildAnchorAggregates(double effectiveDpi, List<CalibrationDayRecord>? cached = null)
    {
        var sessions = cached ?? GetCalibrationSessions();
        var grouped = sessions
            .SelectMany(s => s.CandidateSummaries)
            .GroupBy(c => Math.Round(c.Sensitivity, 3));

        var rows = new List<AnchorAggregateRow>();
        foreach (var g in grouped)
        {
            var items = g.ToList();
            int n = items.Count;
            double mean = items.Average(x => x.CompositeScore);
            double variance = n > 1
                ? items.Sum(x => (x.CompositeScore - mean) * (x.CompositeScore - mean)) / (n - 1)
                : 0.0;
            double stdDev = Math.Sqrt(variance);
            double sens = g.Key;
            double cm360 = effectiveDpi > 0 ? (360.0 * 2.54) / (effectiveDpi * sens * 0.07) : 0.0;

            rows.Add(new AnchorAggregateRow
            {
                Sensitivity = sens,
                CmPer360 = cm360,
                SessionCount = n,
                MeanScore = mean,
                StdDev = stdDev,
                ConsistencyAdjustedScore = mean - (0.35 * stdDev),
                AvgOvershoot = items.Average(x => x.AvgOvershoot)
            });
        }

        return rows
            .OrderByDescending(r => r.SessionCount >= 2 ? 1 : 0)
            .ThenByDescending(r => r.ConsistencyAdjustedScore)
            .ToList();
    }

    public long InsertReadiness(ReadinessRecord rec)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO readiness_checks
                (date_local, timestamp_local, sens_used, effective_dpi, mood_score, hand_feel_code, sleep_hours,
                 micro_score, wide_score, track_score, composite_score, avg_overshoot, avg_ttk_ms, avg_micro_corr_ms,
                 jitter_rms, status_code, baseline_source, diagnosis_text, warmup_recipe)
            VALUES
                ($date, $ts, $sens, $dpi, $mood, $hand, $sleep,
                 $micro, $wide, $track, $comp, $ov, $ttk, $mcorr,
                 $jit, $status, $bsrc, $diag, $recipe);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$date", rec.DateLocal);
        cmd.Parameters.AddWithValue("$ts", rec.TimestampLocal);
        cmd.Parameters.AddWithValue("$sens", rec.SensUsed);
        cmd.Parameters.AddWithValue("$dpi", rec.EffectiveDpi);
        cmd.Parameters.AddWithValue("$mood", rec.MoodScore);
        cmd.Parameters.AddWithValue("$hand", rec.HandFeelCode);
        cmd.Parameters.AddWithValue("$sleep", rec.SleepHours);
        cmd.Parameters.AddWithValue("$micro", rec.MicroScore);
        cmd.Parameters.AddWithValue("$wide", rec.WideScore);
        cmd.Parameters.AddWithValue("$track", rec.TrackScore);
        cmd.Parameters.AddWithValue("$comp", rec.CompositeScore);
        cmd.Parameters.AddWithValue("$ov", rec.AvgOvershoot);
        cmd.Parameters.AddWithValue("$ttk", rec.AvgTtkMs);
        cmd.Parameters.AddWithValue("$mcorr", rec.AvgMicroCorrMs);
        cmd.Parameters.AddWithValue("$jit", rec.JitterRms);
        cmd.Parameters.AddWithValue("$status", rec.StatusCode);
        cmd.Parameters.AddWithValue("$bsrc", rec.BaselineSource);
        cmd.Parameters.AddWithValue("$diag", rec.DiagnosisText);
        cmd.Parameters.AddWithValue("$recipe", rec.WarmupRecipe);

        long id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        rec.Id = id;
        return id;
    }

    /// <summary>Mengembalikan riwayat readiness terbaru lebih dulu (ORDER BY id DESC).</summary>
    public List<ReadinessRecord> GetReadinessRecords(int limit = 100)
    {
        var list = new List<ReadinessRecord>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, date_local, timestamp_local, sens_used, effective_dpi, mood_score, hand_feel_code, sleep_hours,
                   micro_score, wide_score, track_score, composite_score, avg_overshoot, avg_ttk_ms, avg_micro_corr_ms,
                   jitter_rms, status_code, baseline_source, diagnosis_text, warmup_recipe
            FROM readiness_checks
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ReadinessRecord
            {
                Id = r.GetInt64(0),
                DateLocal = r.GetString(1),
                TimestampLocal = r.GetString(2),
                SensUsed = r.GetDouble(3),
                EffectiveDpi = r.GetDouble(4),
                MoodScore = r.GetInt32(5),
                HandFeelCode = r.GetInt32(6),
                SleepHours = r.GetDouble(7),
                MicroScore = r.GetDouble(8),
                WideScore = r.GetDouble(9),
                TrackScore = r.GetDouble(10),
                CompositeScore = r.GetDouble(11),
                AvgOvershoot = r.GetDouble(12),
                AvgTtkMs = r.GetDouble(13),
                AvgMicroCorrMs = r.GetDouble(14),
                JitterRms = r.GetDouble(15),
                StatusCode = r.GetString(16),
                BaselineSource = r.GetString(17),
                DiagnosisText = r.GetString(18),
                WarmupRecipe = r.GetString(19)
            });
        }
        return list;
    }

    public long? GetLatestReadinessIdForDate(string dateLocal)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM readiness_checks WHERE date_local = $d ORDER BY id DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$d", dateLocal);
        object? val = cmd.ExecuteScalar();
        return val == null || val == DBNull.Value ? null : Convert.ToInt64(val, CultureInfo.InvariantCulture);
    }

    public long InsertMatchLog(MatchLogRecord rec)
    {
        if (!rec.ReadinessId.HasValue)
            rec.ReadinessId = GetLatestReadinessIdForDate(rec.DateLocal);

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO match_logs
                (date_local, timestamp_local, result, kills, deaths, assists, hs_pct, mood_score, sens_used, death_cause, note, readiness_id)
            VALUES
                ($date, $ts, $res, $k, $d, $a, $hs, $mood, $sens, $cause, $note, $rid);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$date", rec.DateLocal);
        cmd.Parameters.AddWithValue("$ts", rec.TimestampLocal);
        cmd.Parameters.AddWithValue("$res", rec.Result);
        cmd.Parameters.AddWithValue("$k", rec.Kills);
        cmd.Parameters.AddWithValue("$d", rec.Deaths);
        cmd.Parameters.AddWithValue("$a", rec.Assists);
        cmd.Parameters.AddWithValue("$hs", rec.HsPct);
        cmd.Parameters.AddWithValue("$mood", rec.MoodScore);
        cmd.Parameters.AddWithValue("$sens", rec.SensUsed);
        cmd.Parameters.AddWithValue("$cause", rec.DeathCause);
        cmd.Parameters.AddWithValue("$note", rec.Note ?? "");
        cmd.Parameters.AddWithValue("$rid", (object?)rec.ReadinessId ?? DBNull.Value);

        long id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        rec.Id = id;
        return id;
    }

    /// <summary>Mengembalikan log match terbaru lebih dulu (ORDER BY id DESC).</summary>
    public List<MatchLogRecord> GetMatchLogs(int limit = 200)
    {
        var list = new List<MatchLogRecord>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, date_local, timestamp_local, result, kills, deaths, assists, hs_pct, mood_score, sens_used, death_cause, note, readiness_id
            FROM match_logs
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new MatchLogRecord
            {
                Id = r.GetInt64(0),
                DateLocal = r.GetString(1),
                TimestampLocal = r.GetString(2),
                Result = r.GetString(3),
                Kills = r.GetInt32(4),
                Deaths = r.GetInt32(5),
                Assists = r.GetInt32(6),
                HsPct = r.GetDouble(7),
                MoodScore = r.GetInt32(8),
                SensUsed = r.GetDouble(9),
                DeathCause = r.GetString(10),
                Note = r.GetString(11),
                ReadinessId = r.IsDBNull(12) ? null : r.GetInt64(12)
            });
        }
        return list;
    }

    public bool DeleteMatchLog(long id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM match_logs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public long InsertMovementSession(MovementSessionRecord rec)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO movement_sessions
                (date_local, timestamp_local, drill_mode, distance_m, duration_sec,
                 total_shots, hits, clean_shots, early_shots, late_shots, overburst_shots,
                 accuracy_pct, clean_pct, avg_speed_mps, avg_stationary_ms, avg_flip_deadzone_ms,
                 composite_score, sens_used, effective_dpi)
            VALUES
                ($date, $ts, $drill, $dist, $dur,
                 $tot, $hits, $clean, $early, $late, $over,
                 $acc, $cleanPct, $spd, $statMs, $flipMs,
                 $comp, $sens, $dpi);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$date", rec.DateLocal);
        cmd.Parameters.AddWithValue("$ts", rec.TimestampLocal);
        cmd.Parameters.AddWithValue("$drill", rec.DrillMode);
        cmd.Parameters.AddWithValue("$dist", rec.DistanceM);
        cmd.Parameters.AddWithValue("$dur", rec.DurationSec);
        cmd.Parameters.AddWithValue("$tot", rec.TotalShots);
        cmd.Parameters.AddWithValue("$hits", rec.Hits);
        cmd.Parameters.AddWithValue("$clean", rec.CleanShots);
        cmd.Parameters.AddWithValue("$early", rec.EarlyShots);
        cmd.Parameters.AddWithValue("$late", rec.LateShots);
        cmd.Parameters.AddWithValue("$over", rec.OverBurstShots);
        cmd.Parameters.AddWithValue("$acc", rec.AccuracyPct);
        cmd.Parameters.AddWithValue("$cleanPct", rec.CleanPct);
        cmd.Parameters.AddWithValue("$spd", rec.AvgSpeedMps);
        cmd.Parameters.AddWithValue("$statMs", rec.AvgStationaryMs);
        cmd.Parameters.AddWithValue("$flipMs", rec.AvgFlipDeadzoneMs);
        cmd.Parameters.AddWithValue("$comp", rec.CompositeScore);
        cmd.Parameters.AddWithValue("$sens", rec.SensUsed);
        cmd.Parameters.AddWithValue("$dpi", rec.EffectiveDpi);

        long id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        rec.Id = id;
        return id;
    }

    public List<MovementSessionRecord> GetMovementSessions(int limit = 100)
    {
        var list = new List<MovementSessionRecord>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, date_local, timestamp_local, drill_mode, distance_m, duration_sec,
                   total_shots, hits, clean_shots, early_shots, late_shots, overburst_shots,
                   accuracy_pct, clean_pct, avg_speed_mps, avg_stationary_ms, avg_flip_deadzone_ms,
                   composite_score, sens_used, effective_dpi
            FROM movement_sessions
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new MovementSessionRecord
            {
                Id = r.GetInt64(0),
                DateLocal = r.GetString(1),
                TimestampLocal = r.GetString(2),
                DrillMode = r.GetString(3),
                DistanceM = r.GetDouble(4),
                DurationSec = r.GetDouble(5),
                TotalShots = r.GetInt32(6),
                Hits = r.GetInt32(7),
                CleanShots = r.GetInt32(8),
                EarlyShots = r.GetInt32(9),
                LateShots = r.GetInt32(10),
                OverBurstShots = r.GetInt32(11),
                AccuracyPct = r.GetDouble(12),
                CleanPct = r.GetDouble(13),
                AvgSpeedMps = r.GetDouble(14),
                AvgStationaryMs = r.GetDouble(15),
                AvgFlipDeadzoneMs = r.GetDouble(16),
                CompositeScore = r.GetDouble(17),
                SensUsed = r.GetDouble(18),
                EffectiveDpi = r.GetDouble(19)
            });
        }
        return list;
    }

    public long? GetLatestMatchLogIdForDate(string dateLocal)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id FROM match_logs WHERE date_local = $d ORDER BY id DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$d", dateLocal);
        object? val = cmd.ExecuteScalar();
        return val == null || val == DBNull.Value ? null : Convert.ToInt64(val, CultureInfo.InvariantCulture);
    }

    public long InsertGamesenseQuizSession(GamesenseQuizRecord rec)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO gamesense_quiz_sessions
                (date_local, timestamp_local, category_filter, total_questions, correct_count,
                 accuracy_pct, avg_decision_ms, weakest_category, answers_json)
            VALUES
                ($date, $ts, $filter, $tot, $ok,
                 $acc, $ms, $weak, $json);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$date", rec.DateLocal);
        cmd.Parameters.AddWithValue("$ts", rec.TimestampLocal);
        cmd.Parameters.AddWithValue("$filter", rec.CategoryFilter);
        cmd.Parameters.AddWithValue("$tot", rec.TotalQuestions);
        cmd.Parameters.AddWithValue("$ok", rec.CorrectCount);
        cmd.Parameters.AddWithValue("$acc", rec.AccuracyPct);
        cmd.Parameters.AddWithValue("$ms", rec.AvgDecisionMs);
        cmd.Parameters.AddWithValue("$weak", rec.WeakestCategory ?? "");
        cmd.Parameters.AddWithValue("$json", rec.AnswersJson ?? "[]");

        long id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        rec.Id = id;
        return id;
    }

    public List<GamesenseQuizRecord> GetGamesenseQuizSessions(int limit = 100)
    {
        var list = new List<GamesenseQuizRecord>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, date_local, timestamp_local, category_filter, total_questions, correct_count,
                   accuracy_pct, avg_decision_ms, weakest_category, answers_json
            FROM gamesense_quiz_sessions
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new GamesenseQuizRecord
            {
                Id = r.GetInt64(0),
                DateLocal = r.GetString(1),
                TimestampLocal = r.GetString(2),
                CategoryFilter = r.GetString(3),
                TotalQuestions = r.GetInt32(4),
                CorrectCount = r.GetInt32(5),
                AccuracyPct = r.GetDouble(6),
                AvgDecisionMs = r.GetDouble(7),
                WeakestCategory = r.GetString(8),
                AnswersJson = r.GetString(9)
            });
        }
        return list;
    }

    public long InsertReplayReview(ReplayReviewRecord rec)
    {
        if (!rec.MatchLogId.HasValue)
            rec.MatchLogId = GetLatestMatchLogIdForDate(rec.DateLocal);

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO replay_reviews
                (date_local, timestamp_local, map_name, round_label, match_result, death_cause,
                 checks_passed, checks_total, checks_mask, lesson_note, match_log_id)
            VALUES
                ($date, $ts, $map, $round, $res, $cause,
                 $passed, $total, $mask, $note, $mid);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$date", rec.DateLocal);
        cmd.Parameters.AddWithValue("$ts", rec.TimestampLocal);
        cmd.Parameters.AddWithValue("$map", rec.MapName);
        cmd.Parameters.AddWithValue("$round", rec.RoundLabel);
        cmd.Parameters.AddWithValue("$res", rec.MatchResult);
        cmd.Parameters.AddWithValue("$cause", rec.DeathCause);
        cmd.Parameters.AddWithValue("$passed", rec.ChecksPassed);
        cmd.Parameters.AddWithValue("$total", rec.ChecksTotal);
        cmd.Parameters.AddWithValue("$mask", rec.ChecksMask);
        cmd.Parameters.AddWithValue("$note", rec.LessonNote ?? "");
        cmd.Parameters.AddWithValue("$mid", (object?)rec.MatchLogId ?? DBNull.Value);

        long id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        rec.Id = id;
        return id;
    }

    public List<ReplayReviewRecord> GetReplayReviews(int limit = 150)
    {
        var list = new List<ReplayReviewRecord>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, date_local, timestamp_local, map_name, round_label, match_result, death_cause,
                   checks_passed, checks_total, checks_mask, lesson_note, match_log_id
            FROM replay_reviews
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ReplayReviewRecord
            {
                Id = r.GetInt64(0),
                DateLocal = r.GetString(1),
                TimestampLocal = r.GetString(2),
                MapName = r.GetString(3),
                RoundLabel = r.GetString(4),
                MatchResult = r.GetString(5),
                DeathCause = r.GetString(6),
                ChecksPassed = r.GetInt32(7),
                ChecksTotal = r.GetInt32(8),
                ChecksMask = r.GetInt32(9),
                LessonNote = r.GetString(10),
                MatchLogId = r.IsDBNull(11) ? null : r.GetInt64(11)
            });
        }
        return list;
    }

    public bool DeleteReplayReview(long id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM replay_reviews WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }
}