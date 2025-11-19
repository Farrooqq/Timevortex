// Copyright QUANTOWER LLC. © 2017-2024. All rights reserved.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using TradingPlatform.BusinessLayer;

namespace ChronometricAnalysis;

/// <summary>
/// Swing Chronometric Analyst - Specialized for extracting precise time intervals 
/// from ZigZag swing data to build temporal forecasting models
/// </summary>
public sealed class SwingChronometricAnalyst : Indicator
{
    #region Input Parameters
    [InputParameter("Deviation Percentage", 0, 0.1, 5.0, 0.1, 1)]
    public double DeviationPercent = 1.0;

    [InputParameter("Minimum Swing Bars", 1, 3, 50, 1, 0)]
    public int MinSwingBars = 5;

    [InputParameter("Maximum Swing Duration (bars)", 2, 50, 500, 1, 0)]
    public int MaxSwingBars = 200;

    [InputParameter("Swing Storage Limit", 3, 10, 100, 1, 0)]
    public int MaxSwingsStored = 40; // Store 20 swings + buffer
    #endregion

    #region Swing Data Structures
    public class SwingPoint
    {
        public DateTime Timestamp { get; set; }
        public double Price { get; set; }
        public string Type { get; set; } // "high" or "low"
        public int BarIndex { get; set; }
        public int DurationBars { get; set; }
        public double DurationMinutes { get; set; }
        public double PriceChangePercent { get; set; }
        public int SequenceNumber { get; set; }
    }

    public class SwingMovement
    {
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public string MovementType { get; set; } // "upward" or "downward"
        public string StartSwingType { get; set; }
        public string EndSwingType { get; set; }
        public double DurationMinutes { get; set; }
        public int DurationBars { get; set; }
        public double StartPrice { get; set; }
        public double EndPrice { get; set; }
        public double PriceChange { get; set; }
        public double PriceChangePercent { get; set; }
        public int SequencePosition { get; set; }
    }

    public class TemporalDataset
    {
        public List<SwingPoint> AllSwingPoints { get; set; } = new List<SwingPoint>();
        public List<SwingMovement> UpwardMovements { get; set; } = new List<SwingMovement>();
        public List<SwingMovement> DownwardMovements { get; set; } = new List<SwingMovement>();
        public DateTime LastAnalysisTime { get; set; }
        public int TotalSwingCount => AllSwingPoints.Count;
        public int MovementCount => UpwardMovements.Count + DownwardMovements.Count;
    }
    #endregion

    #region Private Variables
    private TemporalDataset temporalData;
    private int direction;
    private double lastTurnPoint;
    private int trendLineLength;
    private int retracementLength;
    private int swingSequenceCounter;
    private DateTime lastSwingTime;
    private bool isInitialized;
    #endregion

    #region Public Properties for External Access
    public TemporalDataset CurrentTemporalData => temporalData;
    public bool HasSufficientData => temporalData.AllSwingPoints.Count >= 4; // Minimum 2 complete movements
    public int SwingCount => temporalData.AllSwingPoints.Count;
    public int MovementCount => temporalData.MovementCount;
    #endregion

    public override string ShortName => $"ChronoAnalyst ({this.DeviationPercent}%)";
    public override string HelpLink => "https://help.quantower.com/analytics-panels/chart/technical-indicators/trend/zigzag";
    public override string SourceCodeLink => "https://github.com/Quantower/Scripts/blob/main/Indicators/SwingChronometricAnalyst.cs";

    public SwingChronometricAnalyst()
        : base()
    {
        this.Name = "Swing Chronometric Analyst";
        this.Description = "Specialized ZigZag implementation for extracting precise swing time intervals for temporal forecasting models";

        // Main ZigZag line
        this.AddLineSeries("ZigZag", Color.DodgerBlue, 2, LineStyle.Solid);
        this.SeparateWindow = false;
    }

    protected override void OnInit()
    {
        temporalData = new TemporalDataset();
        direction = 1;
        lastTurnPoint = 0;
        trendLineLength = 0;
        retracementLength = 0;
        swingSequenceCounter = 0;
        lastSwingTime = DateTime.MinValue;
        isInitialized = false;

        Log("Swing Chronometric Analyst initialized", StrategyLogType.System);
    }

    protected override void OnUpdate(UpdateArgs args)
    {
        if (this.Count == 0) return;

        // Update ZigZag calculation
        UpdateZigZag(args);

        // Update temporal dataset
        UpdateTemporalDataset();
    }

    private void UpdateZigZag(UpdateArgs args)
    {
        if (args.Reason != UpdateReason.NewTick)
        {
            this.trendLineLength++;
            this.retracementLength++;
        }

        double high = this.High(0);
        double low = this.Low(0);

        // Initialize lastTurnPoint on first run
        if (!isInitialized)
        {
            lastTurnPoint = high;
            isInitialized = true;
            return;
        }

        // Uptrend detection
        if (direction == 1)
        {
            // Trend continues
            if (high >= lastTurnPoint)
            {
                lastTurnPoint = high;
                retracementLength = 0;
                DrawTrendLine(trendLineLength + 1);
                return;
            }
            // Trend reversal - Swing Low detected
            if (low <= lastTurnPoint - lastTurnPoint * DeviationPercent / 100)
            {
                ProcessSwingPoint(this.Time(0), low, "low");
                lastTurnPoint = low;
                direction = -1;
                trendLineLength = retracementLength;
                retracementLength = 0;
                DrawTrendLine(trendLineLength + 1);
                return;
            }
        }
        // Downtrend detection
        if (direction == -1)
        {
            // Trend continues
            if (low <= lastTurnPoint)
            {
                lastTurnPoint = low;
                retracementLength = 0;
                DrawTrendLine(trendLineLength + 1);
                return;
            }
            // Trend reversal - Swing High detected
            if (high >= lastTurnPoint + lastTurnPoint * DeviationPercent / 100)
            {
                ProcessSwingPoint(this.Time(0), high, "high");
                lastTurnPoint = high;
                direction = 1;
                trendLineLength = retracementLength;
                retracementLength = 0;
                DrawTrendLine(trendLineLength + 1);
                return;
            }
        }
    }

    private void ProcessSwingPoint(DateTime time, double price, string type)
    {
        // Validate minimum time between swings
        if (lastSwingTime != DateTime.MinValue)
        {
            TimeSpan timeSinceLastSwing = time - lastSwingTime;
            double minSwingMinutes = MinSwingBars * this.GetBarTimeFrame().TotalMinutes;
            
            if (timeSinceLastSwing.TotalMinutes < minSwingMinutes)
                return;

            // Validate maximum swing duration
            if (timeSinceLastSwing.TotalMinutes > MaxSwingBars * this.GetBarTimeFrame().TotalMinutes)
                return;
        }

        swingSequenceCounter++;
        
        var swingPoint = new SwingPoint
        {
            Timestamp = time,
            Price = price,
            Type = type,
            BarIndex = this.Count - 1,
            SequenceNumber = swingSequenceCounter
        };

        // Calculate duration from previous swing
        if (temporalData.AllSwingPoints.Count > 0)
        {
            var lastSwing = temporalData.AllSwingPoints.Last();
            TimeSpan duration = time - lastSwing.Timestamp;
            swingPoint.DurationMinutes = duration.TotalMinutes;
            swingPoint.DurationBars = (int)(duration.TotalMinutes / this.GetBarTimeFrame().TotalMinutes);
            
            // Calculate price change percentage
            swingPoint.PriceChangePercent = ((price - lastSwing.Price) / lastSwing.Price) * 100;
        }

        // Add to swing points collection
        temporalData.AllSwingPoints.Add(swingPoint);
        lastSwingTime = time;

        // Maintain storage limits
        while (temporalData.AllSwingPoints.Count > MaxSwingsStored)
        {
            temporalData.AllSwingPoints.RemoveAt(0);
        }

        Log($"Swing {type.ToUpper()} #{swingSequenceCounter}: {time:MM/dd HH:mm} at {price:F4} " +
            $"({swingPoint.DurationMinutes:F1} min)", StrategyLogType.Trading);

        // Update movement sequences
        UpdateMovementSequences();
    }

    private void UpdateMovementSequences()
    {
        temporalData.UpwardMovements.Clear();
        temporalData.DownwardMovements.Clear();

        // Process all swing points to create movement sequences
        for (int i = 0; i < temporalData.AllSwingPoints.Count - 1; i++)
        {
            var currentSwing = temporalData.AllSwingPoints[i];
            var nextSwing = temporalData.AllSwingPoints[i + 1];

            // Only process valid alternating sequences
            if ((currentSwing.Type == "low" && nextSwing.Type == "high") || 
                (currentSwing.Type == "high" && nextSwing.Type == "low"))
            {
                string movementType = currentSwing.Type == "low" ? "upward" : "downward";
                TimeSpan duration = nextSwing.Timestamp - currentSwing.Timestamp;
                double priceChange = nextSwing.Price - currentSwing.Price;
                double priceChangePercent = (priceChange / currentSwing.Price) * 100;

                var movement = new SwingMovement
                {
                    StartTime = currentSwing.Timestamp,
                    EndTime = nextSwing.Timestamp,
                    MovementType = movementType,
                    StartSwingType = currentSwing.Type,
                    EndSwingType = nextSwing.Type,
                    DurationMinutes = duration.TotalMinutes,
                    DurationBars = (int)(duration.TotalMinutes / this.GetBarTimeFrame().TotalMinutes),
                    StartPrice = currentSwing.Price,
                    EndPrice = nextSwing.Price,
                    PriceChange = priceChange,
                    PriceChangePercent = priceChangePercent,
                    SequencePosition = i
                };

                if (movementType == "upward")
                    temporalData.UpwardMovements.Add(movement);
                else
                    temporalData.DownwardMovements.Add(movement);
            }
        }

        // Maintain recent movements (last 20 of each type)
        temporalData.UpwardMovements = temporalData.UpwardMovements.TakeLast(20).ToList();
        temporalData.DownwardMovements = temporalData.DownwardMovements.TakeLast(20).ToList();

        temporalData.LastAnalysisTime = DateTime.Now;
    }

    private void UpdateTemporalDataset()
    {
        // This method can be expanded for real-time dataset validation
        // and quality control checks
    }

    #region Public Methods for External Analysis
    public List<SwingMovement> GetRecentUpwardMovements(int count = 10)
    {
        return temporalData.UpwardMovements.TakeLast(count).ToList();
    }

    public List<SwingMovement> GetRecentDownwardMovements(int count = 10)
    {
        return temporalData.DownwardMovements.TakeLast(count).ToList();
    }

    public List<SwingPoint> GetRecentSwingPoints(int count = 20)
    {
        return temporalData.AllSwingPoints.TakeLast(count).ToList();
    }

    public TemporalStats CalculateTemporalStats()
    {
        var stats = new TemporalStats();

        if (temporalData.UpwardMovements.Count > 0)
        {
            var upDurations = temporalData.UpwardMovements.Select(m => m.DurationMinutes).ToList();
            stats.UpwardStats = CalculateMovementStats(upDurations, "upward");
        }

        if (temporalData.DownwardMovements.Count > 0)
        {
            var downDurations = temporalData.DownwardMovements.Select(m => m.DurationMinutes).ToList();
            stats.DownwardStats = CalculateMovementStats(downDurations, "downward");
        }

        stats.TotalSwingPoints = temporalData.AllSwingPoints.Count;
        stats.TotalMovements = temporalData.MovementCount;
        stats.LastUpdateTime = temporalData.LastAnalysisTime;
        stats.DataQualityScore = CalculateDataQualityScore();

        return stats;
    }

    public bool IsDataReadyForForecasting()
    {
        return temporalData.UpwardMovements.Count >= 3 && 
               temporalData.DownwardMovements.Count >= 3 &&
               temporalData.AllSwingPoints.Count >= 6;
    }
    #endregion

    #region Statistical Calculations
    private MovementStats CalculateMovementStats(List<double> durations, string movementType)
    {
        if (durations.Count == 0)
            return new MovementStats { MovementType = movementType };

        return new MovementStats
        {
            MovementType = movementType,
            Count = durations.Count,
            MeanDuration = durations.Average(),
            MedianDuration = CalculateMedian(durations),
            StdDuration = CalculateStandardDeviation(durations),
            MinDuration = durations.Min(),
            MaxDuration = durations.Max(),
            RecentDuration = durations.Last(),
            DurationRange = durations.Max() - durations.Min()
        };
    }

    private double CalculateDataQualityScore()
    {
        if (temporalData.AllSwingPoints.Count < 4) return 0.0;

        double score = 0.0;
        int components = 0;

        // Data completeness
        double completeness = (double)temporalData.AllSwingPoints.Count / 20.0;
        score += Math.Min(completeness, 1.0);
        components++;

        // Movement alternation quality
        if (temporalData.MovementCount >= 2)
        {
            double alternationScore = CalculateAlternationQuality();
            score += alternationScore;
            components++;
        }

        // Temporal consistency
        if (temporalData.UpwardMovements.Count >= 2)
        {
            var upDurations = temporalData.UpwardMovements.Select(m => m.DurationMinutes).ToList();
            double upConsistency = 1.0 - (CalculateStandardDeviation(upDurations) / upDurations.Average());
            score += Math.Max(0, upConsistency);
            components++;
        }

        if (temporalData.DownwardMovements.Count >= 2)
        {
            var downDurations = temporalData.DownwardMovements.Select(m => m.DurationMinutes).ToList();
            double downConsistency = 1.0 - (CalculateStandardDeviation(downDurations) / downDurations.Average());
            score += Math.Max(0, downConsistency);
            components++;
        }

        return components > 0 ? score / components : 0.0;
    }

    private double CalculateAlternationQuality()
    {
        int validAlternations = 0;
        int totalPairs = temporalData.AllSwingPoints.Count - 1;

        for (int i = 0; i < totalPairs; i++)
        {
            var current = temporalData.AllSwingPoints[i];
            var next = temporalData.AllSwingPoints[i + 1];

            if ((current.Type == "low" && next.Type == "high") || 
                (current.Type == "high" && next.Type == "low"))
            {
                validAlternations++;
            }
        }

        return totalPairs > 0 ? (double)validAlternations / totalPairs : 0.0;
    }

    private double CalculateMedian(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        int count = sorted.Count;
        
        if (count % 2 == 0)
            return (sorted[count / 2 - 1] + sorted[count / 2]) / 2.0;
        else
            return sorted[count / 2];
    }

    private double CalculateStandardDeviation(List<double> values)
    {
        if (values.Count == 0) return 0.0;
        
        double mean = values.Average();
        double sum = values.Sum(v => Math.Pow(v - mean, 2));
        return Math.Sqrt(sum / values.Count);
    }
    #endregion

    private void DrawTrendLine(int x)
    {
        if (x > this.Count - 1) return;

        double high = this.High(0);
        double low = this.Low(0);

        for (int i = 0; i < x; i++)
        {
            double y = (direction > 0) ? high - i * (high - this.Low(x - 1)) / (x - 1) : low - i * (low - this.High(x - 1)) / (x - 1);
            this.SetValue(y, 0, i);
        }
    }

    private TimeSpan GetBarTimeFrame()
    {
        if (this.Count < 2) return TimeSpan.FromMinutes(1);
        return this.Time(0) - this.Time(1);
    }

    public override IList<SettingItem> Settings
    {
        get
        {
            var settings = base.Settings;

            settings.Add(new SettingItemGroup("Swing Detection", new List<SettingItem>
            {
                new SettingItemDouble("DeviationPercent", this.DeviationPercent, 0.1, 5.0)
                {
                    Text = "Deviation Percentage",
                    Format = SettingItemFormat.Double
                },
                new SettingItemInteger("MinSwingBars", this.MinSwingBars, 3, 50)
                {
                    Text = "Minimum Swing Bars"
                },
                new SettingItemInteger("MaxSwingBars", this.MaxSwingBars, 50, 500)
                {
                    Text = "Maximum Swing Bars"
                }
            }));

            settings.Add(new SettingItemGroup("Data Storage", new List<SettingItem>
            {
                new SettingItemInteger("MaxSwingsStored", this.MaxSwingsStored, 10, 100)
                {
                    Text = "Maximum Swings Stored"
                }
            }));

            return settings;
        }
        set => base.Settings = value;
    }

    public override IList<StrategyMetric> GetMetrics()
    {
        var metrics = new List<StrategyMetric>();

        metrics.Add(new StrategyMetric("Total Swing Points", temporalData.AllSwingPoints.Count.ToString()));
        metrics.Add(new StrategyMetric("Upward Movements", temporalData.UpwardMovements.Count.ToString()));
        metrics.Add(new StrategyMetric("Downward Movements", temporalData.DownwardMovements.Count.ToString()));
        
        if (temporalData.AllSwingPoints.Count >= 2)
        {
            var stats = CalculateTemporalStats();
            metrics.Add(new StrategyMetric("Data Quality Score", $"{stats.DataQualityScore:P0}"));
            metrics.Add(new StrategyMetric("Ready for Forecasting", IsDataReadyForForecasting().ToString()));
        }

        return metrics;
    }
}

#region Supporting Data Structures for External Analysis
public class MovementStats
{
    public string MovementType { get; set; }
    public int Count { get; set; }
    public double MeanDuration { get; set; }
    public double MedianDuration { get; set; }
    public double StdDuration { get; set; }
    public double MinDuration { get; set; }
    public double MaxDuration { get; set; }
    public double RecentDuration { get; set; }
    public double DurationRange { get; set; }
}

public class TemporalStats
{
    public MovementStats UpwardStats { get; set; }
    public MovementStats DownwardStats { get; set; }
    public int TotalSwingPoints { get; set; }
    public int TotalMovements { get; set; }
    public DateTime LastUpdateTime { get; set; }
    public double DataQualityScore { get; set; }
}
#endregion