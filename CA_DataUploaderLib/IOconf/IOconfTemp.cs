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

        public static void RegisterLoaders(IIOconfLoader loader)
        {
            loader.AddLoader(TypeKName, NewTypeK);
            loader.AddLoader(TypeJName, NewTypeJ);
            loader.AddLoader("TypeB", (r, l) => NewProbe(r, l, "TypeB", 0));
            loader.AddLoader("TypeE", (r, l) => NewProbe(r, l, "TypeE", 1));
            loader.AddLoader("TypeN", (r, l) => NewProbe(r, l, "TypeN", 4));
            loader.AddLoader("TypeR", (r, l) => NewProbe(r, l, "TypeR", 5));
            loader.AddLoader("TypeS", (r, l) => NewProbe(r, l, "TypeS", 6));
            loader.AddLoader("TypeT", (r, l) => NewProbe(r, l, "TypeT", 7));
            loader.AddLoader("Pt100", (r, l) => NewProbe(r, l, "Pt100", 8));
            loader.AddLoader("Pt1000", (r, l) => NewProbe(r, l, "Pt1000", 9));
        }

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
            if (Skip)
                return;
            if (IsRtd && (list.Count <= 4 || !double.TryParse(list[4], NumberStyles.Float, CultureInfo.InvariantCulture, out _leadResistance)
                || !double.IsFinite(_leadResistance) || _leadResistance < 0))
                throw new FormatException($"{type}: lead resistance must be a nonnegative finite number: {row}");
            if (list.Count > 3 && list[3].Equals("all", StringComparison.InvariantCultureIgnoreCase))
            {
                if (!IsTypeJOrK)
                    throw new FormatException($"{type}: all is not supported: {row}");
                CALog.LogInfoAndConsoleLn(LogID.A, $"Warning: {type} 'all' is deprecated: {row}");
                AllJunction = true;
                PortNumber = 1;
            }
            else if (!HasPort)
                throw new FormatException($"{type}: invalid port number: {row}");
        }

        public override void ValidateDependencies(IIOconf ioconf)
        {
            base.ValidateDependencies(ioconf);
            if (Skip)
                return;

            if (Map.BoardSettings is not TemperatureSettings settings)
                throw new FormatException($"Incompatible board settings for temperature sensor: {Row}");
            settings.AddProbe(this, Map);
        }

        private sealed class TemperatureSettings : BoardSettings
        {
            private readonly List<IOconfTemp> assigned = [];

            public TemperatureSettings()
            {
                SkipCalibrationWhenHeaderIsMissing = true;
            }

            public void AddProbe(IOconfTemp probe, IOconfMap map)
            {
                var incompatible = assigned.FirstOrDefault(p => p.IsRtd != probe.IsRtd);
                if (incompatible != null)
                    throw new FormatException($"Thermocouples and RTDs cannot share board {map.BoxName}. IO.conf lines:{Environment.NewLine}{incompatible.Row}{Environment.NewLine}{probe.Row}");
                var duplicate = assigned.FirstOrDefault(p => p.PortNumber == probe.PortNumber);
                if (duplicate != null)
                    throw new FormatException($"Duplicate temperature port {probe.PortNumber} on {map.BoxName}. IO.conf lines:{Environment.NewLine}{duplicate.Row}{Environment.NewLine}{probe.Row}");
                if (assigned.Count == 0)
                    map.OnBoardDetected += (_, _) => ConfigureDetectedBoard(map);
                assigned.Add(probe);
            }

            private void ConfigureDetectedBoard(IOconfMap map)
            {
                var board = map.Board ?? throw new InvalidOperationException($"Missing detected board for {map.BoxName}");
                if (string.IsNullOrEmpty(board.Calibration))
                {
                    Disconnect("The detected board did not report a temperature calibration header");
                    return;
                }

                var usesProbeTypes = ProbeTypeCalibrationFormat.IsMatch(board.Calibration);
                if (!usesProbeTypes && !CoefficientCalibrationFormat.IsMatch(board.Calibration))
                {
                    Disconnect($"The detected board reported an unrecognized temperature calibration header: '{board.Calibration}'");
                    return;
                }

                var unsupportedProbes = assigned.Where(p => !p.IsTypeJOrK).ToArray();
                if (!usesProbeTypes && unsupportedProbes.Length > 0)
                {
                    Disconnect("The board's reported calibration format supports only TypeJ and TypeK probes, but IO.conf specifies other probe types", unsupportedProbes);
                    return;
                }
                if (usesProbeTypes && (assigned[0].IsRtd ? board.SubProductType is not ("1" or "2") : board.SubProductType != "0"))
                {
                    Disconnect($"The probes configured in IO.conf are incompatible with the detected board's subtype '{board.SubProductType ?? "unknown"}' (expected {(assigned[0].IsRtd ? "RTD subtype 1 or 2" : "thermocouple subtype 0")})", assigned);
                    return;
                }
                if (!usesProbeTypes && board.SubProductType is "1" or "2")
                {
                    Disconnect($"The detected board reported RTD subtype '{board.SubProductType}' with a calibration format that supports only TypeJ and TypeK probes", assigned);
                    return;
                }

                var portEntries = board.Calibration.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1);
                var ports = new List<int>();
                foreach (var entry in portEntries)
                {
                    if (!int.TryParse(entry.AsSpan(0, entry.IndexOf(',')), NumberStyles.None, CultureInfo.InvariantCulture, out var port))
                    {
                        Disconnect($"The detected board reported an invalid calibration port in '{entry}'");
                        return;
                    }
                    ports.Add(port);
                }
                if (ports.Distinct().Count() != ports.Count)
                {
                    Disconnect("The detected board reported duplicate ports in its temperature calibration header");
                    return;
                }
                var internalTemperaturePort = ports.Count + 1;
                var missingPorts = assigned.Where(p => !ports.Contains(p.PortNumber) && p.PortNumber != internalTemperaturePort).ToArray();
                if (missingPorts.Length > 0)
                {
                    Disconnect($"IO.conf specifies temperature ports not reported in the board's calibration header; port {internalTemperaturePort} is also allowed for internal temperature", missingPorts);
                    return;
                }
                var configured = assigned.Where(p => ports.Contains(p.PortNumber)).ToDictionary(p => p.PortNumber);
                Calibration = usesProbeTypes
                    ? BuildProbeTypeCalibration(ports, configured, board.SubProductType == "0" ? ThermocoupleDefault : RtdDefault)
                    : BuildCoefficientCalibration(ports, configured);

                void Disconnect(string reason, IEnumerable<IOconfTemp>? affected = null)
                {
                    Calibration = null;
                    map.ForceDisconnectBoard().GetAwaiter().GetResult();
                    var rows = affected == null ? "" : Environment.NewLine + string.Join(Environment.NewLine, affected.Select(p => p.Row));
                    CALog.LogErrorAndConsoleLn(LogID.A, $"{reason} on {map.BoxName}; board disconnected. IO.conf:{Environment.NewLine}{map.Row}{rows}");
                }
            }

            private static string BuildCoefficientCalibration(IEnumerable<int> ports, Dictionary<int, IOconfTemp> probes)
            {
                return "CAL " + string.Join(' ', ports.Select(port =>
                    $"{port},{(probes.TryGetValue(port, out var probe) && probe._probeType == 2 ? TypeJCoefficients : TypeKCoefficients)}"));
            }

            private static string BuildProbeTypeCalibration(IEnumerable<int> ports, Dictionary<int, IOconfTemp> probes, string defaultCalibration) =>
                "CAL " + string.Join(' ', ports.Select(port =>
                    probes.TryGetValue(port, out var probe)
                        ? $"{port},{probe._leadResistance.ToString("G", CultureInfo.InvariantCulture)},0,{probe._probeType}"
                        : $"{port},{defaultCalibration}"));
        }
    }
}
