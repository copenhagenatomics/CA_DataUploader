#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using CA_DataUploaderLib.Extensions;

namespace CA_DataUploaderLib.IOconf
{
    public partial class BoardSettings
    {
        public static BoardSettings Default { get; } = new BoardSettings();

        public int DefaultBaudRate { get; set; } = 0;
        public int MillisecondsBetweenReads { get; set; } = 100;
        public int MaxMillisecondsWithoutNewValues { get; set; } = 2000;
        public int SecondsBetweenReopens { get; set; } = 3;
        public bool SkipBoardAutoDetection { get; set; } = false;
        public LineParser Parser { get; set; } = LineParser.Default;
        public char ValuesEndOfLineChar { get; set; } = '\n';
        public string? Calibration { get; set; }
        public bool SkipCalibrationWhenHeaderIsMissing { get; set; } = false;
        internal virtual string? CalibrationSaveCommand => "CAL w";
        internal virtual TimeSpan CalibrationResponseTimeout => TimeSpan.FromMilliseconds(500);
        internal virtual TimeSpan CalibrationSaveTimeout => TimeSpan.FromSeconds(5);

        internal virtual bool SupportsCalibrationResponses(string? compileDate) =>
            DateTime.TryParseExact(compileDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && date >= new DateTime(2026, 11, 2);

        internal virtual bool TryParseCalibrationResponse(string line, out CalibrationResponse response)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            response = default;
            if (parts.Length != 3 || parts[0] != "CAL" ||
                (parts[2] != "success" && parts[2] != "failed"))
                return false;

            var port = 0;
            if (parts[1] != "w" &&
                (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port <= 0))
                return false;

            response = new CalibrationResponse(parts[1] == "w" ? null : port, parts[2] == "success");
            return true;
        }

        internal virtual Dictionary<int, string>? ParseCalibrationEntries(string calibration)
        {
            var entries = calibration.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (entries.Length == 0 || entries[0] != "CAL")
                return null;

            var ports = new Dictionary<int, string>();
            foreach (var entry in entries.Skip(1))
            {
                var separator = entry.IndexOf(',');
                if (separator <= 0 || !int.TryParse(entry[..separator], out var port) || port <= 0 ||
                    !ports.TryAdd(port, entry))
                    throw new FormatException($"Cannot track invalid or duplicate calibration entry '{entry}'");
            }
            if (ports.Count == 0)
                throw new FormatException("Cannot track calibration without port entries");
            return ports;
        }

        internal virtual string? MergeConfirmedCalibration(
            string? previousCalibration, IReadOnlyDictionary<int, string> confirmed, out HashSet<int> unreported)
        {
            unreported = new HashSet<int>(confirmed.Keys);
            var previous = previousCalibration?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (previous is not { Length: > 1 } || previous[0] != "CAL")
                return null;

            for (int i = 1; i < previous.Length; i++)
            {
                var separator = previous[i].IndexOf(',');
                if (separator > 0 && int.TryParse(previous[i].AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var port) &&
                    unreported.Remove(port))
                    previous[i] = confirmed[port];
            }
            return string.Join(' ', previous);
        }

        internal readonly record struct CalibrationResponse(int? Port, bool Success);

        ///<remarks>index is 0 based</remarks>
        public void SetCalibrationAtIndex(string defaultCalibration, char value, int index)
        {
            var currCalibration = Calibration ?? defaultCalibration;
            Calibration = string.Create(currCalibration.Length, currCalibration, (chars, currCalibration) => 
            {
                for (int i = 0; i < chars.Length; i++)
                    chars[i] = (i == index) ? value : currCalibration[i];
            });
        }

        public partial class LineParser
        {
            public static LineParser Default { get; } = new LineParser();
            protected static readonly Regex _hasCommaSeparatedNumbers = HasCommaSeparatedNumbersRegex();

            /// <returns>the list of doubles, or null when the line did not match the expected format</returns>
            public virtual (List<double>?, uint) TryParseAsDoubleList(string line)
            {
                var status = 0U;
                var lineMatch = _hasCommaSeparatedNumbers.Match(line);
                if (!lineMatch.Success)
                    return (null, status);

                if (lineMatch.Groups["Status"].Success)
                    uint.TryParse(lineMatch.Groups["Status"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out status);

                return (lineMatch.Groups["Values"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(ParseValue)
                    .ToList(), status);
            }

            public virtual bool MatchesValuesFormat(string line) => _hasCommaSeparatedNumbers.IsMatch(line);

            public virtual bool IsExpectedNonValuesLine(string line) => false;

            /// <remarks>supports the infinity values reported by boards as inf/-inf/+inf</remarks>
            protected static double ParseValue(string value) => value switch
            {
                _ when value.EndsWith("inf", StringComparison.OrdinalIgnoreCase) => value.StartsWith('-') ? double.NegativeInfinity : double.PositiveInfinity,
                _ => value.ToDouble()
            };

            [GeneratedRegex(@"^\s*(?<Values>[+-]?(?:inf|(?:[0-9]*[.])?[0-9]+)\s*(?:,\s*[+-]?(?:inf|(?:[0-9]*[.])?[0-9]+)\s*)*)(?:,\s*0x(?<Status>[0-9a-fA-F]+))?,?\s*$", RegexOptions.IgnoreCase)]
            private static partial Regex HasCommaSeparatedNumbersRegex();
        }
    }
}