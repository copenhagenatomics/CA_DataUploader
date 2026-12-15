using System;
using System.Collections.Generic;

namespace CA_DataUploaderLib.IOconf
{
    public class IOconfInput : IOconfRow, IIOconfRowWithBoardState
    {
        private readonly BoardSettings _boardSettings = BoardSettings.Default;
        private IOconfMap? _map;

        public IOconfInput(string row, int lineNum, string type) : this(row, lineNum, type, true, BoardSettings.Default) { }
        public IOconfInput(string row, int lineNum, string type, bool parsePortRequired, BoardSettings boardSettings)
            : this(row, lineNum, type, parsePortRequired, boardSettings, 2) { }
        protected IOconfInput(string row, int lineNum, string type, bool parsePortRequired, BoardSettings boardSettings, int boxNameIndex) : base(row, lineNum, type)
        {
            Format = $"{type};Name;BoxName;[port number]";
            var list = ToList();
            if (list.Count <= boxNameIndex)
                throw new FormatException($"{type}: missing box name: {row}");
            (HasPort, Skip, PortNumber) = GetPort(row, type, parsePortRequired, list, boxNameIndex + 1);
            BoxName = list[boxNameIndex];
            BoardStateName = BaseSensorBox.GetBoxStateName(BoxName);
            _boardSettings = boardSettings;
        }

        public IOconfInput(string row, int lineNum, string type, IOconfMap map, int portNumber) : base(row, lineNum, type)
        {
            Format = $"{type};Name;BoxName;[port number]";
            PortNumber = portNumber;
            BoxName = map.BoxName;
            Map = map;
            BoardStateName = BaseSensorBox.GetBoxStateName(BoxName);
        }

        public override void ValidateDependencies(IIOconf ioconf)
        {
            if (_map is not null) return;

            Map = GetMap(ioconf, BoxName, _boardSettings, Skip);
        }

        public override IEnumerable<string> GetExpandedSensorNames()
        {
            yield return Name;
        }

        public virtual bool IsSpecialDisconnectValue(double value) => false;

        public string BoxName { get; init; }
        public string BoardStateName { get; }
        /// <summary>the 1-based port number</summary>
        public int PortNumber = 1;

        public bool Skip { get; init; }
        public IOconfMap Map
        {
            get => _map ?? throw new InvalidOperationException($"Call {nameof(ValidateDependencies)} before accessing {nameof(Map)}.");
            private set => _map = value;
        }
        protected bool HasPort { get; }
        public bool Upload { get; init; } = true;

        private static (bool hasPort, bool skip, int port) GetPort(string row, string type, bool parsePortRequired, List<string> list, int portIndex = 3)
        {
            if (list.Count > portIndex && int.TryParse(list[portIndex], out var port))
            {
                if (port < 1) throw new FormatException($"{type}: port numbers must start at 1 {row}");
                return (true, false, port);
            }
            else if (parsePortRequired)
                throw new FormatException($"{type}: wrong port number: {row}");
            else if (list.Count > portIndex && "skip".Equals(list[portIndex], StringComparison.InvariantCultureIgnoreCase))
                return (false, true, 1);
            else
                return (false, false, 1);
        }

        public class Expandable : IOconfRow, IIOconfRowWithBoardState
        {
            private readonly BoardSettings _boardSettings;
            private IOconfMap? _map;

            public Expandable(string row, int lineNum, string type, bool parsePortRequired, BoardSettings boardSettings) : base(row, lineNum, type)
            {
                Format = $"{type};Name;BoxName;[port number]";
                var list = ToList();
                (_, var skip, PortNumber) = GetPort(row, type, parsePortRequired, list);
                if (skip)
                    throw new FormatException($"{type}: unexpected skip: {row}");
                BoxName = list[2];
                BoardStateName = BaseSensorBox.GetBoxStateName(BoxName);
                _boardSettings = boardSettings;
            }

            public override void ValidateDependencies(IIOconf ioconf)
            {
                Map = GetMap(ioconf, BoxName, _boardSettings);
            }

            public virtual IEnumerable<IOconfInput> GetExpandedConf()
            {
                var portNumber = PortNumber;
                foreach (var input in GetExpandedSensorNames())
                    yield return NewInput(input, portNumber++);
            }

            public string BoxName { get; }
            public string BoardStateName { get; }
            /// <summary>the 1-based port number</summary>
            public int PortNumber = 1;

            public IOconfMap Map
            {
                get => _map ?? throw new InvalidOperationException($"Call {nameof(ValidateDependencies)} before accessing {nameof(Map)}.");
                private set => _map = value;
            }

            protected IOconfInput NewInput(string name, int portNumber) => 
                new(Row, LineNumber, Type, Map, portNumber) { Name = name };
        }
    }
}
