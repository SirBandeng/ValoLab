using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ValoLab.Calibration;

public enum DrillType
{
    MicroFlick,
    WideFlick,
    SmoothTracking
}

public enum CalibrationPhase
{
    PreMood,
    PreHandFeel,
    ReadyBlock,
    RunningBlock,
    DaySummary,
    HistoryView
}

public sealed class CandidateBlockResult
{
    public double Sensitivity { get; set; }
    public string Drill { get; set; } = "";
    public int Hits { get; set; }
    public int Shots { get; set; }
    public double Accuracy { get; set; }
    public double AvgTtkMs { get; set; }
    public double AvgMicroCorrectionMs { get; set; }
    public double AvgOvershoot { get; set; }
    public double TrackingOnTargetRatio { get; set; }
    public double AvgTrackingErrorDeg { get; set; }
    public double JitterErrVelRmsDegPerSec { get; set; }
    public double Score { get; set; }
}

public sealed class CandidateDaySummary
{
    public double Sensitivity { get; set; }
    public double CmPer360 { get; set; }
    public double MicroScore { get; set; }
    public double WideScore { get; set; }
    public double TrackScore { get; set; }
    public double CompositeScore { get; set; }
    public double AvgOvershoot { get; set; }
    public double AvgMicroCorrMs { get; set; }
    public string Diagnosis { get; set; } = "";
}

public sealed class CalibrationDayRecord
{
    public string DateLocal { get; set; } = "";
    public string TimestampLocal { get; set; } = "";
    public int SessionIndex { get; set; }
    public int MoodScore { get; set; }
    public int HandFeelCode { get; set; } // 1=Rileks, 2=Normal, 3=Tegang/Lelah
    public string DisplayMode { get; set; } = "Windowed";
    public double EffectiveDpi { get; set; }
    public List<CandidateBlockResult> BlockResults { get; set; } = new();
    public List<CandidateDaySummary> CandidateSummaries { get; set; } = new();
}

public sealed class AnchorAggregateRow
{
    public double Sensitivity { get; set; }
    public double CmPer360 { get; set; }
    public int SessionCount { get; set; }
    public double MeanScore { get; set; }
    public double StdDev { get; set; }
    public double ConsistencyAdjustedScore { get; set; }
    public double AvgOvershoot { get; set; }
}

public sealed class CalibrationStore
{
    private const string DefaultPath = "calibration_history.json";
    public List<CalibrationDayRecord> Sessions { get; private set; } = new();

    public void Load(string path = DefaultPath)
    {
        try
        {
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var data = JsonSerializer.Deserialize<List<CalibrationDayRecord>>(json);
                if (data != null) Sessions = data;
            }
        }
        catch
        {
            Sessions = new List<CalibrationDayRecord>();
        }
    }

    public void Save(string path = DefaultPath)
    {
        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(path, JsonSerializer.Serialize(Sessions, opts));
    }

    public void AddAndSave(CalibrationDayRecord record, string path = DefaultPath)
    {
        Sessions.Add(record);
        Save(path);
    }

    public int DistinctDayCount => Sessions
        .Select(s => s.DateLocal)
        .Where(d => !string.IsNullOrWhiteSpace(d))
        .Distinct()
        .Count();

    /// <summary>
    /// Agregasi lintas sesi dengan penalti variansi (StdDev) untuk menghukum sens yang tidak stabil.
    /// </summary>
    public List<AnchorAggregateRow> BuildAnchorAggregates(double effectiveDpi)
    {
        var grouped = Sessions
            .SelectMany(s => s.CandidateSummaries)
            .GroupBy(c => Math.Round(c.Sensitivity, 3));

        var rows = new List<AnchorAggregateRow>();
        foreach (var g in grouped)
        {
            var list = g.ToList();
            int n = list.Count;
            double mean = list.Average(x => x.CompositeScore);
            double variance = n > 1
                ? list.Sum(x => (x.CompositeScore - mean) * (x.CompositeScore - mean)) / (n - 1)
                : 0.0;
            double stdDev = Math.Sqrt(variance);
            double adjusted = mean - (0.35 * stdDev);
            double sens = g.Key;
            double cm360 = effectiveDpi > 0 ? (360.0 * 2.54) / (effectiveDpi * sens * 0.07) : 0.0;

            rows.Add(new AnchorAggregateRow
            {
                Sensitivity = sens,
                CmPer360 = cm360,
                SessionCount = n,
                MeanScore = mean,
                StdDev = stdDev,
                ConsistencyAdjustedScore = adjusted,
                AvgOvershoot = list.Average(x => x.AvgOvershoot)
            });
        }

        return rows
            .OrderByDescending(r => r.SessionCount >= 2 ? 1 : 0)
            .ThenByDescending(r => r.ConsistencyAdjustedScore)
            .ToList();
    }
}