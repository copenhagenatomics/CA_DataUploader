using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CA_DataUploaderLib.IOconf
{
    public class IOconfTemp : IOconfInput
    {
        private static readonly Regex CoefficientCalibrationFormat = new(@"^CAL(?: +[1-9][0-9]*,[^,\s]+,[^,\s]+)+$", RegexOptions.CultureInvariant);
        private static readonly Regex ProbeTypeCalibrationFormat = new(@"^CAL(?: +[1-9][0-9]*,[^,\s]+,[^,\s]+,[^,\s]+)+$", RegexOptions.CultureInvariant);
        public const string TypeKName = "TypeK";
        public const string TypeJName = "TypeJ";
        public bool AllJunction { get; }
        public override bool IsSpecialDisconnectValue(double value) => value >= 10000;

        public static IOconfTemp NewTypeK(string row, int lineNum) => new(row, lineNum, TypeKName, 3);
        public static IOconfTemp NewTypeJ(string row, int lineNum) => new(row, lineNum, TypeJName, 2);
        public static IOconfTemp NewProbe(string row, int lineNum, string type, int probeType) => new(row, lineNum, type, probeType);

        // The coefficient format uses ten decimal places to match the board's calibration header.
        private const string TypeKCoefficients = "0.0000412760,0.0000407300";
        private const string TypeJCoefficients = "0.0000579530,0.0000521360";
        private const string ThermocoupleDefault = "0,0,3";
        private const string RtdDefault = "0,0,8";
        private readonly int _probeType;
        private readonly double _leadResistance;
        private bool IsRtd => _probeType >= 8;
        private bool IsTypeJOrK => _probeType is 2 or 3;

        private IOconfTemp(string row, int lineNum, string type, int probeType) :
            base(row, lineNum, type, false, new TemperatureSettings())
        {
            _probeType = probeType;
            Format = IsRtd ? $"{type};Name;BoxName;PortNumber;LeadResistance" : $"{type};Name;BoxName;PortNumber";
            var list = ToList();
            if (IsRtd && (list.Count <= 4 || !double.TryParse(list[4], NumberStyles.Float, CultureInfo.InvariantCulture, out _leadResistance)
                || !double.IsFinite(_leadResistance) || _leadResistance < 0))
                throw new FormatException($"{type}: lead resistance must be a nonnegative finite number: {row}");
            if (Skip)
                return;
            if (list.Count > 3 && list[3].Equals("all", StringComparison.InvariantCultureIgnoreCase))
            {
                if (!IsTypeJOrK)
                    throw new FormatException($"{type}: all is not supported: {row}");
                CALog.LogInfoAndConsoleLn(LogID.A, $"Warning: {type} 'all' is deprecated: {row}");
                AllJunction = true;
                PortNumber = 1;
            }
            else if (!HasPort || PortNumber < 1 || PortNumber > 34)
                throw new FormatException($"{type}: invalid port number: {row}");
            else if (!IsTypeJOrK && PortNumber > 10)
                throw new FormatException($"{type}: probe port number must be between 1 and 10: {row}");
        }

        public override void ValidateDependencies(IIOconf ioconf)
        {
            base.ValidateDependencies(ioconf);
            if (Skip)
                return;

            if (Map.BoardSettings is not TemperatureSettings settings)
                throw new FormatException($"Incompatible board settings for temperature sensor: {Row}");
            if (settings.Assigned.Any(p => p.IsRtd != IsRtd))
                throw new FormatException($"Thermocouples and RTDs cannot share board {BoxName}");

            settings.Assigned.Add(this);
            if (PortNumber <= 10)
                settings.Probes[PortNumber] = this;
            if (!settings.Registered)
            {
                settings.Registered = true;
                Map.OnBoardDetected += (_, _) => ConfigureDetectedBoard(Map, settings);
            }
        }

        private static void ConfigureDetectedBoard(IOconfMap map, TemperatureSettings settings)
        {
            var board = map.Board ?? throw new InvalidOperationException($"Missing detected board for {map.BoxName}");
            var probes = settings.Assigned.ToArray();
            if (probes.Length == 0)
                return;
            if (string.IsNullOrEmpty(board.Calibration))
            {
                settings.Calibration = BuildCoefficientCalibration(settings.Assigned);
                return; // MCUBoard reports the missing header and skips the calibration write.
            }

            var usesProbeTypes = ProbeTypeCalibrationFormat.IsMatch(board.Calibration);
            if (!usesProbeTypes && !CoefficientCalibrationFormat.IsMatch(board.Calibration))
            {
                settings.Calibration = null;
                CALog.LogErrorAndConsoleLn(LogID.A, $"Unrecognized temperature calibration header on {map.BoxName}; calibration was not sent.");
                return;
            }

            if ((!usesProbeTypes && probes.Any(p => !p.IsTypeJOrK)) ||
                (usesProbeTypes && (probes[0].IsRtd ? board.SubProductType is not ("1" or "2") : board.SubProductType != "0")) ||
                (!usesProbeTypes && board.SubProductType is "1" or "2"))
            {
                CALog.LogErrorAndConsoleLn(LogID.A, $"Unsupported temperature probe configuration on {map.BoxName}; disconnecting board.");
                map.ForceDisconnectBoard().GetAwaiter().GetResult();
                return;
            }
            if (!usesProbeTypes)
            {
                settings.Calibration = BuildCoefficientCalibration(settings.Assigned);
                return;
            }

            var ports = board.Calibration.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1).Select(entry => entry[..entry.IndexOf(',')]).ToArray();
            if (ports.Distinct().Count() != ports.Length)
            {
                settings.Calibration = null;
                CALog.LogErrorAndConsoleLn(LogID.A, $"Duplicate temperature calibration ports on {map.BoxName}; calibration was not sent.");
                return;
            }
            var configured = settings.Probes.ToDictionary(pair => pair.Key.ToString(CultureInfo.InvariantCulture), pair => pair.Value);
            if (configured.Keys.Any(port => !ports.Contains(port)))
            {
                CALog.LogErrorAndConsoleLn(LogID.A, $"Configured temperature port is missing from calibration on {map.BoxName}; disconnecting board.");
                map.ForceDisconnectBoard().GetAwaiter().GetResult();
                return;
            }
            var defaultCalibration = board.SubProductType == "0" ? ThermocoupleDefault : RtdDefault;
            var calibration = ports.Select(port => $"{port},{defaultCalibration}").ToArray();
            for (var i = 0; i < ports.Length; i++)
            {
                if (configured.TryGetValue(ports[i], out var probe))
                    calibration[i] = $"{ports[i]},{probe._leadResistance.ToString("G", CultureInfo.InvariantCulture)},0,{probe._probeType}";
            }
            settings.Calibration = "CAL " + string.Join(' ', calibration);
        }

        private static string BuildCoefficientCalibration(IEnumerable<IOconfTemp> probes)
        {
            var calibration = Enumerable.Range(1, 10).Select(i => $"{i},{TypeKCoefficients}").ToArray();
            foreach (var probe in probes.Where(p => p.IsTypeJOrK && p.PortNumber <= 10))
            {
                var coefficients = probe._probeType == 2 ? TypeJCoefficients : TypeKCoefficients;
                calibration[probe.PortNumber - 1] = $"{probe.PortNumber},{coefficients}";
            }
            return "CAL " + string.Join(' ', calibration);
        }

        private sealed class TemperatureSettings : BoardSettings
        {
            public TemperatureSettings()
            {
                SkipCalibrationWhenHeaderIsMissing = true;
            }
            public Dictionary<int, IOconfTemp> Probes { get; } = [];
            public List<IOconfTemp> Assigned { get; } = [];
            public bool Registered { get; set; }
        }
    }
}
