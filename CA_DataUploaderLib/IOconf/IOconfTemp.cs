using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CA_DataUploaderLib.IOconf
{
    public class IOconfTemp : IOconfInput
    {
        public const string TypeKName = "TypeK";
        public const string TypeJName = "TypeJ";
        public bool AllJunction { get; }
        public override bool IsSpecialDisconnectValue(double value) => value >= 10000;

        public static IOconfTemp NewTypeK(string row, int lineNum) => new(row, lineNum, TypeKName, 3);
        public static IOconfTemp NewTypeJ(string row, int lineNum) => new(row, lineNum, TypeJName, 2);
        public static IOconfTemp NewProbe(string row, int lineNum, string type, int probeType) => new(row, lineNum, type, probeType);

        private static readonly string DefaultCalibrations = $"CAL {string.Join(" ", Enumerable.Range(1, 10).Select(i => $"{i},0.0000412760,0.0000407300"))}";
        private readonly int _probeType;
        private readonly double _leadResistance;
        private bool IsRtd => _probeType >= 8;
        private bool IsLegacyType => _probeType is 2 or 3;

        private IOconfTemp(string row, int lineNum, string type, int probeType) :
            base(row, lineNum, type, false, new TemperatureSettings(), probeType >= 8 ? 3 : 2)
        {
            _probeType = probeType;
            Format = IsRtd ? $"{type};Name;LeadResistance;BoxName;PortNumber" : $"{type};Name;BoxName;PortNumber";
            var list = ToList();
            if (IsRtd && (!double.TryParse(list[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _leadResistance)
                || !double.IsFinite(_leadResistance) || _leadResistance < 0))
                throw new FormatException($"{type}: lead resistance must be a nonnegative finite number: {row}");
            if (Skip)
                return;
            var portIndex = IsRtd ? 4 : 3;
            if (list.Count > portIndex && list[portIndex].Equals("all", StringComparison.InvariantCultureIgnoreCase))
            {
                if (!IsLegacyType)
                    throw new FormatException($"{type}: all is not supported: {row}");
                CALog.LogInfoAndConsoleLn(LogID.A, $"Warning: {type} 'all' is deprecated: {row}");
                AllJunction = true;
                PortNumber = 1;
            }
            else if (!HasPort || PortNumber < 1 || PortNumber > 34)
                throw new FormatException($"{type}: invalid port number: {row}");
            else if (!IsLegacyType && PortNumber > 10)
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
            if (IsLegacyType && PortNumber <= 10)
            {
                var legacy = settings.LegacyCalibration.Split(' ');
                var coefficients = _probeType == 2 ? "0.0000579530,0.0000521360" : "0.0000412760,0.0000407300";
                legacy[PortNumber] = $"{PortNumber},{coefficients}";
                settings.Calibration = settings.LegacyCalibration = string.Join(' ', legacy);
            }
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
            var calibration = board.Calibration?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var modern = calibration is { Length: > 1 } && calibration[0] == "CAL" &&
                calibration.Skip(1).All(p => p.Split(',').Length == 4);

            if ((!modern && probes.Any(p => !p.IsLegacyType)) ||
                (modern && (probes[0].IsRtd ? board.SubProductType is not ("1" or "2") : board.SubProductType != "0")) ||
                (!modern && board.SubProductType is "1" or "2"))
            {
                CALog.LogErrorAndConsoleLn(LogID.A, $"Unsupported temperature probe configuration on {map.BoxName}; disconnecting board.");
                map.ForceDisconnectBoard().GetAwaiter().GetResult();
                return;
            }
            if (!modern)
            {
                settings.Calibration = settings.LegacyCalibration;
                settings.CompareCalibrationNumerically = false;
                return;
            }

            var ports = new Dictionary<string, string[]>();
            foreach (var entry in calibration!.Skip(1))
            {
                var fields = entry.Split(',');
                if (!int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port < 1 ||
                    !fields.Skip(1).All(f => double.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)) ||
                    !ports.TryAdd(fields[0], fields))
                {
                    CALog.LogErrorAndConsoleLn(LogID.A, $"Invalid calibration header on {map.BoxName}; disconnecting board.");
                    map.ForceDisconnectBoard().GetAwaiter().GetResult();
                    return;
                }
            }
            foreach (var (port, probe) in settings.Probes)
            {
                var key = port.ToString(CultureInfo.InvariantCulture);
                if (!ports.TryGetValue(key, out var fields))
                {
                    CALog.LogErrorAndConsoleLn(LogID.A, $"Calibration for port {port} is missing on {map.BoxName}; disconnecting board.");
                    map.ForceDisconnectBoard().GetAwaiter().GetResult();
                    return;
                }
                fields[1] = probe._leadResistance.ToString("G", CultureInfo.InvariantCulture);
                fields[2] = "0";
                fields[3] = probe._probeType.ToString(CultureInfo.InvariantCulture);
            }
            settings.Calibration = "CAL " + string.Join(' ', calibration!.Skip(1).Select(p => string.Join(',', ports[p.Split(',')[0]])));
            settings.CompareCalibrationNumerically = true;
        }

        private sealed class TemperatureSettings : BoardSettings
        {
            public TemperatureSettings()
            {
                Calibration = DefaultCalibrations;
                SkipCalibrationWhenHeaderIsMissing = true;
            }
            public Dictionary<int, IOconfTemp> Probes { get; } = [];
            public List<IOconfTemp> Assigned { get; } = [];
            public bool Registered { get; set; }
            public string LegacyCalibration { get; set; } = DefaultCalibrations;
        }
    }
}
