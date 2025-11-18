// Copyright QUANTOWER LLC. © 2017-2024. All rights reserved.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using TradingPlatform.BusinessLayer;

namespace Trend
{
    public sealed class IndicatorZigZagAdvanced : Indicator
    {
        // ---------- Inputs ----------
        [InputParameter("Percent Deviation", 0, 0.01, 100.0, 0.01, 2)]
        public double deviation = 0.5;

        [InputParameter("Use Close for Break (true = close break, false = wick/touch)")]
        public bool useCloseForBreak = true;

        [InputParameter("Show Labels")]
        public bool showLabels = true;

        // ---------- Fibonacci Wavelet Parameters ----------
        [InputParameter("Wavelet Octave Level (k)", 10, 1, 8, 1, 0)]
        public int waveletOctave = 3;

        [InputParameter("Max Harmonic Order (M)", 11, 1, 21, 1, 0)]
        public int maxHarmonicOrder = 8;

        [InputParameter("Musical Ratio Projection", 12)]
        public double musicalRatio = 1.5; // 3/2 perfect fifth

        [InputParameter("Odd-Run Stabilization", 13)]
        public bool useOddRunStabilization = true;

        // ---------- Trading Parameters ----------
        [InputParameter("Trade Size (%)", 20, 0.1, 100.0, 0.1, 1)]
        public double tradeSizePercent = 2.0;

        [InputParameter("Stop Loss (%)", 21, 0.1, 50.0, 0.1, 1)]
        public double stopLossPercent = 1.0;

        [InputParameter("Take Profit (%)", 22, 0.1, 100.0, 0.1, 1)]
        public double takeProfitPercent = 3.0;

        // ---------- Internal Types ----------
        public class Swing
        {
            public double Price;
            public DateTime Time;
            public bool IsHigh;
            public double PercentFromPrev;
            public int BarIndex;
            public int RunLength; // Odd-run length for Paz encoding

            public Swing(double price, DateTime time, bool isHigh, double pctFromPrev = double.NaN, 
                        int barIndex = -1, int runLength = 1)
            {
                Price = price;
                Time = time;
                IsHigh = isHigh;
                PercentFromPrev = pctFromPrev;
                BarIndex = barIndex;
                RunLength = runLength;
            }
        }

        public class FibonacciWavelet
        {
            public int OctaveLevel; // k
            public int TimePosition; // n
            public int HarmonicOrder; // m
            public double Coefficient; // c_n,m
            public double Amplitude;
            public DateTime ProjectionTime;

            public FibonacciWavelet(int k, int n, int m, double coeff, double amp, DateTime time)
            {
                OctaveLevel = k;
                TimePosition = n;
                HarmonicOrder = m;
                Coefficient = coeff;
                Amplitude = amp;
                ProjectionTime = time;
            }
        }

        public class TradeSignal
        {
            public bool IsBuy;
            public double EntryPrice;
            public double StopLoss;
            public double TakeProfit;
            public DateTime SignalTime;
            public string Reason;
            public double Confidence;

            public TradeSignal(bool isBuy, double entry, double sl, double tp, DateTime time, string reason, double confidence)
            {
                IsBuy = isBuy;
                EntryPrice = entry;
                StopLoss = sl;
                TakeProfit = tp;
                SignalTime = time;
                Reason = reason;
                Confidence = confidence;
            }
        }

        // ---------- Storage ----------
        private List<Swing> historical = new List<Swing>();
        private Swing previous = null;
        private Swing current = null;
        private List<FibonacciWavelet> activeWavelets = new List<FibonacciWavelet>();
        private TradeSignal currentSignal = null;
        private bool isInTrade = false;
        
        private int direction = 0;
        private double pivotPrice = double.NaN;
        private bool isInitialized = false;

        // Visual
        private Color upLabelColor = Color.Green;
        private Color downLabelColor = Color.Red;
        private Color waveletColor = Color.Purple;
        private Font labelFont = SystemFonts.DefaultFont;

        public override string ShortName => $"ZZ.Adv Wavelet ({deviation}%)";

        public IndicatorZigZagAdvanced()
        {
            Name = "ZigZag Advanced with Fibonacci Wavelets";
            Description = "Advanced ZigZag with Fibonacci wavelet decomposition and musical ratio forecasting";
            AddLineSeries("ZZ Line", Color.Yellow, 2, LineStyle.Solid);
            SeparateWindow = false;
        }

        protected override void OnInit()
        {
            historical.Clear();
            previous = null;
            current = null;
            activeWavelets.Clear();
            currentSignal = null;
            isInTrade = false;
            direction = 0;
            pivotPrice = double.NaN;
            isInitialized = false;
            this.LinesSeries[0].ClearMarkers();
        }

        // ==================== FIBONACCI WAVELET MATHEMATICS ====================

        /// <summary>
        /// Equation 1: Fibonacci Polynomial Definition
        /// F₀(t) = 1, F₁(t) = t, Fₙ(t) = tFₙ₋₁(t) + Fₙ₋₂(t)
        /// </summary>
        private double FibonacciPolynomial(int n, double t)
        {
            if (n == 0) return 1.0;
            if (n == 1) return t;
            
            double fn_minus2 = 1.0; // F₀
            double fn_minus1 = t;   // F₁
            double fn = 0.0;
            
            for (int i = 2; i <= n; i++)
            {
                fn = t * fn_minus1 + fn_minus2;
                fn_minus2 = fn_minus1;
                fn_minus1 = fn;
            }
            
            return fn;
        }

        /// <summary>
        /// Equation 6: Fibonacci Wavelet Definition
        /// ψₙ,ₘ(t) = sqrt(2^(k-1)) * F̂ₘ(2^(k-1)t - n + 1)
        /// </summary>
        private double FibonacciWaveletFunction(int n, int m, int k, double t)
        {
            double scale = Math.Pow(2, k - 1);
            double translatedTime = scale * t - n + 1;
            
            if (translatedTime < 0.0 || translatedTime >= 1.0)
                return 0.0;
                
            double Fm = FibonacciPolynomial(m, translatedTime);
            double weight = CalculateWaveletWeight(m);
            
            return Math.Sqrt(scale) * Fm / weight;
        }

        private double CalculateWaveletWeight(int m)
        {
            // Approximate normalization weight
            return Math.Sqrt(IntegrateWaveletSquared(m));
        }

        private double IntegrateWaveletSquared(int m)
        {
            // Numerical integration of Fₘ²(t) from 0 to 1
            int steps = 100;
            double sum = 0.0;
            double stepSize = 1.0 / steps;
            
            for (int i = 0; i < steps; i++)
            {
                double t = i * stepSize;
                double Fm = FibonacciPolynomial(m, t);
                sum += Fm * Fm * stepSize;
            }
            
            return sum;
        }

        /// <summary>
        /// Equation 7: Market State Expansion
        /// g(t) ≃ ΣΣ cₙ,ₘ ψₙ,ₘ(t) = CᵀΨ(t)
        /// </summary>
        private List<FibonacciWavelet> DecomposePriceSeries()
        {
            var wavelets = new List<FibonacciWavelet>();
            int currentBarIndex = this.Count - 1;
            
            // Use recent price data for decomposition
            int lookback = (int)Math.Pow(2, waveletOctave - 1);
            lookback = Math.Min(lookback, this.Count - 1);
            
            for (int n = 1; n <= Math.Pow(2, waveletOctave - 1); n++)
            {
                for (int m = 0; m < maxHarmonicOrder; m++)
                {
                    double coefficient = 0.0;
                    double maxAmplitude = 0.0;
                    
                    // Calculate wavelet coefficient (Equation 10-12 simplified)
                    for (int i = 0; i < lookback; i++)
                    {
                        double t = (double)i / lookback;
                        double price = (double)this.Close(this.Count - 1 - i);
                        double waveletValue = FibonacciWaveletFunction(n, m, waveletOctave, t);
                        
                        coefficient += price * waveletValue;
                        maxAmplitude = Math.Max(maxAmplitude, Math.Abs(price * waveletValue));
                    }
                    
                    coefficient /= lookback;
                    
                    if (Math.Abs(coefficient) > 0.01) // Threshold for significant coefficients
                    {
                        // Project future time for this wavelet
                        DateTime projectionTime = CalculateWaveletProjection(n, m, waveletOctave);
                        wavelets.Add(new FibonacciWavelet(waveletOctave, n, m, coefficient, 
                                                         Math.Abs(coefficient), projectionTime));
                    }
                }
            }
            
            return wavelets.OrderByDescending(w => w.Amplitude).ToList();
        }

        private DateTime CalculateWaveletProjection(int n, int m, int k)
        {
            // Use delay operational matrix concept (Equation 16)
            // Ψ(t-τ) = D̃Ψ(t), τ = s/2^(k-1)
            double timeOffset = (double)m / Math.Pow(2, k - 1);
            
            // Apply musical ratio (3/2 perfect fifth)
            timeOffset *= musicalRatio;
            
            int barsOffset = (int)(timeOffset * this.Count);
            barsOffset = StabilizeOddRun(barsOffset); // Paz odd-run stabilization
            
            int targetBar = Math.Min(this.Count - 1 + barsOffset, this.Count * 2);
            return this.GetTime(Math.Min(targetBar, this.Count - 1));
        }

        // ==================== PAZ ENCODING & MUSICAL RATIOS ====================

        /// <summary>
        /// Paz Odd-Run Stabilization: Ensure all run lengths are odd
        /// T_stable = 2 * floor(T_raw/2) + 1
        /// </summary>
        private int StabilizeOddRun(int rawValue)
        {
            if (!useOddRunStabilization) return rawValue;
            
            if (rawValue % 2 == 0)
            {
                // Convert even to nearest odd (prefer smaller change)
                return rawValue + 1;
            }
            return rawValue;
        }

        private double StabilizeOddRun(double rawValue)
        {
            if (!useOddRunStabilization) return rawValue;
            
            int intValue = (int)rawValue;
            int stabilized = StabilizeOddRun(intValue);
            return stabilized + (rawValue - intValue); // Preserve fractional part
        }

        /// <summary>
        /// Perfect Fifth Projection: T_next = T * 3/2
        /// </summary>
        private double ApplyPerfectFifthProjection(double value)
        {
            return value * musicalRatio;
        }

        /// <summary>
        /// 2/3 Power Law for Cycle Identification: L ∝ N^(2/3)
        /// </summary>
        private int CalculateDominantCycleLength()
        {
            int totalBars = this.Count;
            double cycleLength = Math.Pow(totalBars, 2.0/3.0);
            return StabilizeOddRun((int)cycleLength);
        }

        /// <summary>
        /// Fibonacci Base Targets: Target_n = Start + F_n
        /// </summary>
        private List<double> CalculateFibonacciBaseTargets(double startPrice)
        {
            var targets = new List<double>();
            int[] fibSequence = { 1, 1, 2, 3, 5, 8, 13, 21, 34, 55, 89, 144 };
            
            foreach (int fib in fibSequence)
            {
                double target = startPrice + fib * this.Symbol.TickSize;
                targets.Add(target);
            }
            
            return targets;
        }

        // ==================== TRADING LOGIC ====================

        private TradeSignal GenerateTradeSignal()
        {
            if (historical.Count < 2 || activeWavelets.Count == 0)
                return null;

            var recentSwing = historical[historical.Count - 1];
            var currentPrice = (double)this.Close(0);
            
            // Analyze wavelet harmonics for direction
            double bullishStrength = activeWavelets
                .Where(w => w.Coefficient > 0)
                .Sum(w => w.Amplitude);
                
            double bearishStrength = activeWavelets
                .Where(w => w.Coefficient < 0)
                .Sum(w => w.Amplitude);

            double totalStrength = bullishStrength + bearishStrength;
            if (totalStrength == 0) return null;

            double bullishRatio = bullishStrength / totalStrength;
            double confidence = Math.Abs(bullishRatio - 0.5) * 2.0; // 0-1 confidence

            // Minimum confidence threshold
            if (confidence < 0.3) return null;

            bool isBuy = bullishRatio > 0.5;
            
            // Calculate trade levels
            double entryPrice = currentPrice;
            double stopDistance = currentPrice * (stopLossPercent / 100.0);
            double takeProfitDistance = currentPrice * (takeProfitPercent / 100.0);
            
            double stopLoss = isBuy ? currentPrice - stopDistance : currentPrice + stopDistance;
            double takeProfit = isBuy ? currentPrice + takeProfitDistance : currentPrice - takeProfitDistance;
            
            // Apply odd-run stabilization to trade distances
            stopLoss = StabilizeOddRun(stopLoss);
            takeProfit = StabilizeOddRun(takeProfit);

            string reason = $"Wavelet Harmonic: Bullish={bullishRatio:F2}, Confidence={confidence:F2}";
            
            return new TradeSignal(isBuy, entryPrice, stopLoss, takeProfit, 
                                 this.GetTime(0), reason, confidence);
        }

        private void ExecuteTradingLogic()
        {
            // Only one trade at a time
            if (isInTrade) return;

            var newSignal = GenerateTradeSignal();
            if (newSignal != null && newSignal.Confidence > 0.6)
            {
                currentSignal = newSignal;
                ExecuteTrade(currentSignal);
                isInTrade = true;
                
                // Log the trade signal
                this.OutputWriteLine($"TRADE SIGNAL: {(newSignal.IsBuy ? "BUY" : "SELL")} " +
                                   $"at {newSignal.EntryPrice:F4}, " +
                                   $"SL: {newSignal.StopLoss:F4}, " +
                                   $"TP: {newSignal.TakeProfit:F4}, " +
                                   $"Confidence: {newSignal.Confidence:F2}");
            }
        }

        private void ExecuteTrade(TradeSignal signal)
        {
            // In a real implementation, this would connect to your trading API
            // For now, we'll just visualize and log the signals
            
            var marker = new IndicatorLineMarker(
                signal.IsBuy ? Color.LimeGreen : Color.Red,
                IndicatorLineMarkerIconType.UpTriangle,
                IndicatorLineMarkerIconType.DownTriangle
            );
            
            marker.TextSettings.Text = signal.IsBuy ? "BUY" : "SELL";
            marker.TextSettings.Font = labelFont;
            marker.TextSettings.ForeColor = Color.White;
            
            this.LinesSeries[0].SetMarker(0, marker);
        }

        private void CheckTradeExit()
        {
            if (!isInTrade || currentSignal == null) return;
            
            double currentPrice = (double)this.Close(0);
            
            bool hitStopLoss = currentSignal.IsBuy ? 
                currentPrice <= currentSignal.StopLoss : 
                currentPrice >= currentSignal.StopLoss;
                
            bool hitTakeProfit = currentSignal.IsBuy ? 
                currentPrice >= currentSignal.TakeProfit : 
                currentPrice <= currentSignal.TakeProfit;
            
            if (hitStopLoss || hitTakeProfit)
            {
                // Exit trade
                isInTrade = false;
                currentSignal = null;
                
                this.OutputWriteLine($"TRADE EXIT: {(hitTakeProfit ? "TAKE PROFIT" : "STOP LOSS")} " +
                                   $"at {currentPrice:F4}");
            }
        }

        // ==================== MAIN INDICATOR LOGIC ====================

        protected override void OnUpdate(UpdateArgs args)
        {
            if (this.Count == 0) return;

            if (!isInitialized)
            {
                InitializeFirstSwing();
                isInitialized = true;
            }

            if (args.Reason == UpdateReason.NewTick && this.IsRealtime)
            {
                return;
            }

            UpdateCurrentDevelopingSwing();

            if (previous != null && current != null && HasTakenOutPrevious(previous, current))
            {
                ProcessSwingPromotion();
                
                // Recalculate wavelets after significant swing
                activeWavelets = DecomposePriceSeries();
                
                // Generate new trade signals
                ExecuteTradingLogic();
            }

            DetectAndProcessZigZagFlip();
            CheckTradeExit();
            RecalculateLineSeries();
            DrawWaveletProjections();
        }

        private void InitializeFirstSwing()
        {
            double price = (double)this.Close(0);
            DateTime time = this.GetTime(0);
            int barIndex = 0;
            int runLength = 1;

            pivotPrice = price;
            direction = 1;
            current = new Swing(price, time, false, double.NaN, barIndex, runLength);
            previous = null;
            historical.Clear();
        }

        private void ProcessSwingPromotion()
        {
            double pct = double.NaN;
            if (historical.Count > 0)
            {
                var lastHist = historical[historical.Count - 1];
                pct = ((previous.Price - lastHist.Price) / lastHist.Price) * 100.0;
            }
            
            int barIndex = FindBarIndexByTime(previous.Time);
            
            // Calculate odd-run length for Paz encoding
            int runLength = 1;
            if (historical.Count > 0)
            {
                var lastHist = historical[historical.Count - 1];
                runLength = StabilizeOddRun(barIndex - lastHist.BarIndex);
            }
            
            var prevAsHist = new Swing(previous.Price, previous.Time, previous.IsHigh, pct, barIndex, runLength);
            historical.Add(prevAsHist);

            int currentBarIndex = FindBarIndexByTime(current.Time);
            previous = new Swing(current.Price, current.Time, current.IsHigh, double.NaN, currentBarIndex, 1);

            pivotPrice = previous.Price;
            current = new Swing(previous.Price, previous.Time, !previous.IsHigh, double.NaN, currentBarIndex, 1);

            if (showLabels)
            {
                DrawLabelForSwing(historical.Count - 1);
                DrawLabelForPrevious();
            }
        }

        private void DrawWaveletProjections()
        {
            foreach (var wavelet in activeWavelets.Take(5)) // Show top 5 wavelets
            {
                int barIndex = FindBarIndexByTime(wavelet.ProjectionTime);
                if (barIndex >= 0 && barIndex < this.Count)
                {
                    var marker = new IndicatorLineMarker(
                        waveletColor,
                        IndicatorLineMarkerIconType.VerticalLine,
                        IndicatorLineMarkerIconType.VerticalLine
                    );
                    
                    marker.LineStyle = LineStyle.Dash;
                    marker.TextSettings.Text = $"W({wavelet.HarmonicOrder})";
                    marker.TextSettings.Font = labelFont;
                    marker.TextSettings.ForeColor = waveletColor;
                    
                    this.LinesSeries[0].SetMarker(barIndex, marker);
                }
            }
        }

        // ==================== EXISTING METHODS (Updated) ====================

        private int FindBarIndexByTime(DateTime time)
        {
            for (int i = 0; i < Math.Min(1000, this.Count); i++)
            {
                if (this.GetTime(i) == time)
                    return i;
            }
            return -1;
        }

        private void UpdateCurrentDevelopingSwing()
        {
            DateTime time = this.GetTime(0);
            int barIndex = 0;

            if (direction == 1)
            {
                double high = (double)this.High(0);
                if (current == null)
                    current = new Swing(high, time, true, double.NaN, barIndex);
                else if (high > current.Price)
                {
                    current.Price = high;
                    current.Time = time;
                    current.IsHigh = true;
                    current.BarIndex = barIndex;
                }
            }
            else if (direction == -1)
            {
                double low = (double)this.Low(0);
                if (current == null)
                    current = new Swing(low, time, false, double.NaN, barIndex);
                else if (low < current.Price)
                {
                    current.Price = low;
                    current.Time = time;
                    current.IsHigh = false;
                    current.BarIndex = barIndex;
                }
            }
            else
            {
                double c = (double)this.Close(0);
                if (current == null)
                    current = new Swing(c, time, false, double.NaN, barIndex);
                else
                {
                    current.Price = c;
                    current.Time = time;
                    current.BarIndex = barIndex;
                }
            }
        }

        private bool HasTakenOutPrevious(Swing prev, Swing cur)
        {
            if (prev == null || cur == null) return false;

            if (prev.IsHigh)
            {
                return useCloseForBreak ? (double)this.Close(0) > prev.Price : (double)this.High(0) > prev.Price;
            }
            else
            {
                return useCloseForBreak ? (double)this.Close(0) < prev.Price : (double)this.Low(0) < prev.Price;
            }
        }

        private void DetectAndProcessZigZagFlip()
        {
            if (double.IsNaN(pivotPrice))
                pivotPrice = (double)this.Close(0);

            double high = (double)this.High(0);
            double low = (double)this.Low(0);
            double close = (double)this.Close(0);
            int barIndex = 0;

            double upThreshold = pivotPrice + pivotPrice * (deviation / 100.0);
            double downThreshold = pivotPrice - pivotPrice * (deviation / 100.0);

            if (direction == 1)
            {
                bool flip = useCloseForBreak ? (close <= downThreshold) : (low <= downThreshold);
                if (flip)
                {
                    HandleNewPivot(pivotPrice, this.GetTime(0), true, barIndex);
                    pivotPrice = useCloseForBreak ? close : low;
                    direction = -1;
                    current = new Swing(pivotPrice, this.GetTime(0), false, double.NaN, barIndex);
                }
                else if (high > pivotPrice)
                {
                    pivotPrice = high;
                    current = new Swing(pivotPrice, this.GetTime(0), true, double.NaN, barIndex);
                }
            }
            else if (direction == -1)
            {
                bool flip = useCloseForBreak ? (close >= upThreshold) : (high >= upThreshold);
                if (flip)
                {
                    HandleNewPivot(pivotPrice, this.GetTime(0), false, barIndex);
                    pivotPrice = useCloseForBreak ? close : high;
                    direction = 1;
                    current = new Swing(pivotPrice, this.GetTime(0), true, double.NaN, barIndex);
                }
                else if (low < pivotPrice)
                {
                    pivotPrice = low;
                    current = new Swing(pivotPrice, this.GetTime(0), false, double.NaN, barIndex);
                }
            }
            else
            {
                if (high > pivotPrice)
                {
                    direction = 1;
                    pivotPrice = high;
                    current = new Swing(pivotPrice, this.GetTime(0), true, double.NaN, barIndex);
                }
                else if (low < pivotPrice)
                {
                    direction = -1;
                    pivotPrice = low;
                    current = new Swing(pivotPrice, this.GetTime(0), false, double.NaN, barIndex);
                }
            }
        }

        private void HandleNewPivot(double pivot, DateTime time, bool isHigh, int barIndex)
        {
            var newSwing = new Swing(pivot, time, isHigh, double.NaN, barIndex);

            if (previous == null)
            {
                previous = newSwing;
            }
            else
            {
                double pct = double.NaN;
                if (historical.Count > 0)
                {
                    var lastHist = historical[historical.Count - 1];
                    pct = ((previous.Price - lastHist.Price) / lastHist.Price) * 100.0;
                }
                var prevAsHist = new Swing(previous.Price, previous.Time, previous.IsHigh, pct, previous.BarIndex);
                historical.Add(prevAsHist);
                previous = newSwing;
            }

            if (showLabels)
            {
                DrawLabelForPrevious();
            }
        }

        private void RecalculateLineSeries()
        {
            int lookback = Math.Min(this.Count, 500);
            for (int i = 0; i < lookback; i++)
                this.SetValue(double.NaN, 0, i);

            if (previous != null)
            {
                this.SetValue(previous.Price, 0, 0);
            }

            if (current != null)
            {
                this.SetValue(current.Price, 0, 0);
            }
        }

        private void DrawLabelForPrevious()
        {
            if (!showLabels || previous == null) return;

            var marker = new IndicatorLineMarker(
                previous.IsHigh ? upLabelColor : downLabelColor,
                previous.IsHigh ? IndicatorLineMarkerIconType.Text : IndicatorLineMarkerIconType.None,
                previous.IsHigh ? IndicatorLineMarkerIconType.None : IndicatorLineMarkerIconType.Text
            );

            var priceText = this.Symbol.FormatPrice(previous.Price);
            var pctText = previous.PercentFromPrev.Equals(double.NaN) ? string.Empty : $"{Math.Round(previous.PercentFromPrev, 2)}%";
            marker.TextSettings.Text = $"{priceText} {pctText}";
            marker.TextSettings.Font = labelFont;
            this.LinesSeries[0].SetMarker(0, marker);
        }

        private void DrawLabelForSwing(int histIndex)
        {
            if (!showLabels || histIndex < 0 || histIndex >= historical.Count) return;

            var s = historical[histIndex];
            var marker = new IndicatorLineMarker(s.IsHigh ? upLabelColor : downLabelColor, 
                IndicatorLineMarkerIconType.Text, IndicatorLineMarkerIconType.None);
            marker.TextSettings.Text = $"{this.Symbol.FormatPrice(s.Price)} (RL:{s.RunLength})";
            marker.TextSettings.Font = labelFont;
            this.LinesSeries[0].SetMarker(0, marker);
        }

        // ---------- Public Access Methods ----------
        public List<Swing> GetHistoricalSwings() => historical;
        public Swing GetPreviousSwing() => previous;
        public Swing GetCurrentSwing() => current;
        public List<FibonacciWavelet> GetActiveWavelets() => activeWavelets;
        public TradeSignal GetCurrentSignal() => currentSignal;
        public bool IsInTrade() => isInTrade;
    }

    // ==================== ENHANCED TRADING STRATEGY ====================
    public sealed class FibonacciWaveletTradingStrategy : Strategy
    {
        private IndicatorZigZagAdvanced zz;

        [InputParameter("Max Open Trades", 0, 1, 10, 1, 0)]
        public int maxOpenTrades = 1;

        [InputParameter("Use Harmonic Filter", 1)]
        public bool useHarmonicFilter = true;

        protected override void OnRun()
        {
            zz = new IndicatorZigZagAdvanced();
            AddIndicator(zz);
        }

        protected override void OnCalculate()
        {
            var hist = zz.GetHistoricalSwings();
            var wavelets = zz.GetActiveWavelets();
            var currentSignal = zz.GetCurrentSignal();
            var isInTrade = zz.IsInTrade();

            // Log market state analysis
            if (wavelets != null && wavelets.Count > 0)
            {
                var topWavelet = wavelets[0];
                this.OutputWriteLine($"Top Wavelet: k={topWavelet.OctaveLevel}, " +
                                   $"m={topWavelet.HarmonicOrder}, " +
                                   $"Amp={topWavelet.Amplitude:F4}, " +
                                   $"Time={topWavelet.ProjectionTime}");
            }

            // Trading logic based on wavelet harmonics
            if (currentSignal != null && !isInTrade && this.CurrentCountOpenOrders() < maxOpenTrades)
            {
                if (useHarmonicFilter)
                {
                    // Additional harmonic convergence filter
                    if (IsHarmonicConvergence(wavelets))
                    {
                        ExecuteTradeBasedOnSignal(currentSignal);
                    }
                }
                else
                {
                    ExecuteTradeBasedOnSignal(currentSignal);
                }
            }

            // Monitor open trades
            ManageOpenTrades();
        }

        private bool IsHarmonicConvergence(List<IndicatorZigZagAdvanced.FibonacciWavelet> wavelets)
        {
            if (wavelets == null || wavelets.Count < 3) return false;

            // Check if multiple significant wavelets are converging
            var significantWavelets = wavelets.Where(w => w.Amplitude > 0.1).ToList();
            
            if (significantWavelets.Count < 2) return false;

            // Check if wavelets have related harmonic orders (Fibonacci relationships)
            var harmonicOrders = significantWavelets.Select(w => w.HarmonicOrder).ToList();
            return HasFibonacciRelationship(harmonicOrders);
        }

        private bool HasFibonacciRelationship(List<int> orders)
        {
            // Check if orders have Fibonacci relationships (consecutive or golden ratio related)
            for (int i = 0; i < orders.Count - 1; i++)
            {
                for (int j = i + 1; j < orders.Count; j++)
                {
                    int a = orders[i];
                    int b = orders[j];
                    
                    // Check for consecutive Fibonacci numbers
                    if (Math.Abs(a - b) == 1) return true;
                    
                    // Check for golden ratio approximation
                    double ratio = (double)Math.Max(a, b) / Math.Min(a, b);
                    if (Math.Abs(ratio - 1.618) < 0.1) return true;
                }
            }
            return false;
        }

        private void ExecuteTradeBasedOnSignal(IndicatorZigZagAdvanced.TradeSignal signal)
        {
            // This would connect to your broker API in live trading
            // For demonstration, we just log the decision
            
            this.OutputWriteLine($"STRATEGY EXECUTE: {(signal.IsBuy ? "BUY" : "SELL")} " +
                               $"Confidence: {signal.Confidence:F2}, " +
                               $"Reason: {signal.Reason}");
        }

        private void ManageOpenTrades()
        {
            // Add custom trade management logic here
            // Monitor wavelet changes and adjust stops/targets accordingly
        }
    }
}