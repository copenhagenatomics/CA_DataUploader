using System;
using System.IO;
using System.Linq;
using CA_DataUploaderLib;
using CA_DataUploaderLib.IOconf;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace UnitTests
{
    [TestClass]
    public class IOconfTemperatureProbeTests
    {
        [AssemblyInitialize]
        public static void RegisterTemperatureRows(TestContext _) => ThermocoupleBox.RegisterSystemExtensions(IOconfFile.DefaultLoader);

        [TestMethod]
        [DataRow("TypeB", 0)]
        [DataRow("TypeE", 1)]
        [DataRow("TypeJ", 2)]
        [DataRow("TypeK", 3)]
        [DataRow("TypeN", 4)]
        [DataRow("TypeR", 5)]
        [DataRow("TypeS", 6)]
        [DataRow("TypeT", 7)]
        [DataRow("Pt100", 8)]
        [DataRow("Pt1000", 9)]
        public void ModernCalibrationUsesConfiguredProbeType(string type, int id)
        {
            bool rtd = id >= 8;
            var conf = new IOconfFile(["Map; 1234567890; tm", rtd
                ? $"{type}; sensor; tm; 1; 1.2"
                : $"{type}; sensor; tm; 1"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard("1.16.0", rtd ? "1" : "0", "CAL 1,0.000000,0,3 2,0,0,3"));
            Assert.IsNotNull(map.Board);
            Assert.AreEqual($"CAL 1,{(rtd ? "1.2" : "0")},0,{id} 2,0,0,{(rtd ? 8 : 3)}", map.BoardSettings.Calibration);
        }

        [TestMethod]
        [DataRow("-1")]
        [DataRow("NaN")]
        [DataRow("Infinity")]
        [DataRow("0,5")]
        public void RejectsInvalidLeadResistance(string resistance) =>
            Assert.Throws<FormatException>(() => new IOconfFile(["Map; 1234567890; tm", $"Pt100; sensor; tm; 1; {resistance}"]));

        [TestMethod]
        public void RejectsMissingLeadResistance() =>
            Assert.Throws<FormatException>(() => new IOconfFile(["Map; 1234567890; tm", "Pt100; sensor; tm; 1"]));

        [TestMethod]
        [DataRow("Pt100; disabled; tm; skip")]
        [DataRow("Pt1000; disabled; tm; skip; invalid")]
        public void SkippedRtdDoesNotRequireLeadResistance(string row)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeK; active; tm; 1", row]);
            Assert.IsTrue(conf.GetTemp().Single(t => t.Name == "disabled").Skip);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(null, "0", "CAL 1,0,0,3"));
            Assert.AreEqual("CAL 1,0,0,3", map.BoardSettings.Calibration);
        }

        [TestMethod]
        public void SubsystemRegistrationLoadsAllTemperatureTypes()
        {
            var loader = new IOconfLoader();
            Subsystems.RegisterIOConfAndThirdPartyBoardsProtocols(loader);
            var types = new[] { "TypeB", "TypeE", "TypeJ", "TypeK", "TypeN", "TypeR", "TypeS", "TypeT", "Pt100", "Pt1000" };
            foreach (var type in types)
            {
                var row = $"{type}; sensor; tm; 1" + (type.StartsWith("Pt", StringComparison.Ordinal) ? "; 1.2" : "");
                var conf = new IOconfFile(loader, ["Map; 1234567890; tm", row]);
                Assert.AreEqual(type, conf.GetTemp().Single().Type);
            }
        }

        [TestMethod]
        public void RejectsMixedProbeFamilies()
        {
            var error = Assert.Throws<FormatException>(() => new IOconfFile(["Map; 1234567890; tm", "TypeK; one; tm; 1", "Pt100; two; tm; 2; 0"]));
            StringAssert.Contains(error.Message, "TypeK; one; tm; 1");
            StringAssert.Contains(error.Message, "Pt100; two; tm; 2; 0");
        }

        [TestMethod]
        [DoNotParallelize]
        public void MissingCalibrationPortIdentifiesAffectedRows()
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeB; valid; tm; 1", "TypeE; missing; tm; 3"]);
            var map = conf.GetMap().Single();
            using var output = new StringWriter();
            var original = Console.Out;
            try
            {
                Console.SetOut(output);
                map.SetBoard(new TestBoard(null, "0", "CAL 1,0,0,3"));
            }
            finally
            {
                Console.SetOut(original);
            }

            var message = output.ToString();
            StringAssert.Contains(message, "IO.conf specifies temperature ports not reported in the board's calibration header");
            StringAssert.Contains(message, "port 2 is also allowed for internal temperature");
            StringAssert.Contains(message, "board disconnected");
            StringAssert.Contains(message, "Map; 1234567890; tm");
            StringAssert.Contains(message, "TypeE; missing; tm; 3");
            Assert.IsFalse(message.Contains("TypeB; valid; tm; 1", StringComparison.Ordinal));
            Assert.IsNull(map.Board);
        }

        [TestMethod]
        [DoNotParallelize]
        [DataRow("TypeK; sensor; tm; 1", "0", null, "did not report a temperature calibration header")]
        [DataRow("TypeK; sensor; tm; 1", "0", "CAL 1,0", "board reported an unrecognized temperature calibration header: 'CAL 1,0'")]
        [DataRow("TypeK; sensor; tm; 1", "0", "CAL 999999999999999999999,0,0", "board reported an invalid calibration port in '999999999999999999999,0,0'")]
        [DataRow("TypeK; sensor; tm; 1", "0", "CAL 1,0,0 1,0,0", "board reported duplicate ports in its temperature calibration header")]
        [DataRow("TypeB; sensor; tm; 1", "0", "CAL 1,0,0", "board's reported calibration format supports only TypeJ and TypeK")]
        [DataRow("Pt100; sensor; tm; 1; 0", "0", "CAL 1,0,0,8", "probes configured in IO.conf are incompatible with the detected board's subtype '0' (expected RTD subtype 1 or 2)")]
        [DataRow("TypeK; sensor; tm; 1", "1", "CAL 1,0,0", "board reported RTD subtype '1' with a calibration format that supports only TypeJ and TypeK")]
        public void DetectionErrorsIdentifySourceAndAffectedConfiguration(string row, string subtype, string? header, string expected)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", row]);
            var map = conf.GetMap().Single();
            using var output = new StringWriter();
            var original = Console.Out;
            try
            {
                Console.SetOut(output);
                map.SetBoard(new TestBoard(null, subtype, header));
            }
            finally
            {
                Console.SetOut(original);
            }

            var message = output.ToString();
            StringAssert.Contains(message, expected);
            StringAssert.Contains(message, "board disconnected");
            StringAssert.Contains(message, "Map; 1234567890; tm");
            if (expected.Contains("IO.conf", StringComparison.Ordinal) || expected.Contains("only TypeJ and TypeK", StringComparison.Ordinal))
                StringAssert.Contains(message, row);
            Assert.IsNull(map.Board);
        }

        [TestMethod]
        public void NewProbePortMustBeReportedByBoard()
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeB; sensor; tm; 11"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(null, "0", "CAL 1,0,0,3"));
            Assert.IsNull(map.Board);
            map.SetBoard(new TestBoard(null, "0", "CAL 11,0,0,3"));
            Assert.AreEqual("CAL 11,0,0,0", map.BoardSettings.Calibration);
        }

        [TestMethod]
        [DataRow("TypeJ", "CAL 1,old,values 2,old,values", "CAL 1,0.0000412760,0.0000407300 2,0.0000412760,0.0000407300")]
        [DataRow("TypeJ", "CAL 1,0,0,3 2,0,0,3", "CAL 1,0,0,3 2,0,0,3")]
        [DataRow("TypeB", "CAL 1,0,0,3 2,0,0,3", "CAL 1,0,0,3 2,0,0,3")]
        public void InternalTemperaturePortIsNotCalibrated(string type, string header, string expected)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", $"{type}; internal; tm; 3"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(null, "0", header));
            Assert.AreEqual(expected, map.BoardSettings.Calibration);
        }

        [TestMethod]
        public void TypeJOnReportedPortAboveTenIsCalibrated()
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeJ; sensor; tm; 11"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(null, "0", "CAL 11,0,0,3"));
            Assert.AreEqual("CAL 11,0,0,2", map.BoardSettings.Calibration);
        }

        [TestMethod]
        public void SupportsMoreThanThirtyFourPortsAndOneInternalTemperature()
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeJ; sensor; tm; 35", "TypeK; internal; tm; 36"]);
            var map = conf.GetMap().Single();
            var header = "CAL " + string.Join(' ', Enumerable.Range(1, 35).Select(p => $"{p},0,0,3"));
            map.SetBoard(new TestBoard(null, "0", header));
            var calibration = map.BoardSettings.Calibration!;
            Assert.AreEqual(36, calibration.Split(' ').Length);
            StringAssert.Contains(calibration, "35,0,0,2");
            Assert.IsFalse(calibration.Contains("36,", StringComparison.Ordinal));
        }

        [TestMethod]
        [DataRow(11, true)]
        [DataRow(12, false)]
        public void TenPortBoardAllowsOnlyOneAdditionalInternalPort(int port, bool connected)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", $"TypeK; internal; tm; {port}"]);
            var map = conf.GetMap().Single();
            var header = "CAL " + string.Join(' ', Enumerable.Range(1, 10).Select(p => $"{p},0,0,3"));
            map.SetBoard(new TestBoard(null, "0", header));
            Assert.AreEqual(connected, map.Board != null);
            if (connected)
                Assert.AreEqual(header, map.BoardSettings.Calibration);
        }

        [TestMethod]
        public void DuplicatePortsAreRejectedDuringConfiguration()
        {
            var error = Assert.Throws<FormatException>(() => new IOconfFile([
                "Map; 1234567890; tm", "TypeJ; first; tm; 1", "TypeK; second; tm; 1"]));
            StringAssert.Contains(error.Message, "TypeJ; first; tm; 1");
            StringAssert.Contains(error.Message, "TypeK; second; tm; 1");
        }

        [TestMethod]
        [DataRow("TypeB; sensor; tm; all")]
        [DataRow("Pt100; sensor; tm; all; 0")]
        public void RejectsAllForNewProbeTypes(string row) =>
            Assert.Throws<FormatException>(() => new IOconfFile(["Map; 1234567890; tm", row]));

        [TestMethod]
        [DataRow("TypeK")]
        [DataRow("TypeJ")]
        public void LegacyAllRemainsSupported(string type)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", $"{type}; sensor; tm; all"]);
            Assert.IsTrue(conf.GetTemp().Single().AllJunction);
        }

        [TestMethod]
        [DataRow("1.15.0", "0", "CAL 1,0.0000412760,0.0000407300")]
        [DataRow("1.16.0", "1", "CAL 1,0,0,3")]
        public void UnsupportedNewProbeDisconnectsBoard(string? version, string? subtype, string? calibration)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeB; sensor; tm; 1"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(version, subtype, calibration));
            Assert.IsNull(map.Board);
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow("commit-hash")]
        public void ModernFormatDoesNotRequireFirmwareVersion(string? version)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeB; sensor; tm; 2"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(version, "0", "CAL 1,old,values,here 2,old,values,here"));
            Assert.AreEqual("CAL 1,0,0,3 2,0,0,0", map.BoardSettings.Calibration);
        }

        [TestMethod]
        [DataRow("CAL 1,0,0,3 2,0,0")]
        [DataRow("CAL 1,0")]
        [DataRow("CAL 1,0,0,3 1,0,0,3")]
        public void UnrecognizedHeaderDisconnectsBoard(string header)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeK; sensor; tm; 1"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard("1.16.0", "0", header));
            Assert.IsNull(map.Board);
            Assert.IsNull(map.BoardSettings.Calibration);
        }

        [TestMethod]
        public void MissingHeaderDisconnectsNewProbeBoard()
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeB; sensor; tm; 1"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(null, null, null));
            Assert.IsNull(map.Board);
        }

        [TestMethod]
        public void LegacyTypeJStillUsesOriginalCalibration()
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeJ; sensor; tm; 2"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard("1.15.0", "0", "CAL 1,0.0000412760,0.0000407300 2,0.0000412760,0.0000407300"));
            Assert.IsNotNull(map.Board);
            var entries = map.BoardSettings.Calibration!.Split(' ');
            Assert.AreEqual(3, entries.Length);
            Assert.AreEqual("1,0.0000412760,0.0000407300", entries[1]);
            Assert.AreEqual("2,0.0000579530,0.0000521360", entries[2]);
        }

        [TestMethod]
        public void CoefficientCalibrationAppliesConfiguredPorts()
        {
            var conf = new IOconfFile([
                "Map; 1234567890; tm",
                "TypeJ; first; tm; 1",
                "TypeJ; last; tm; 10"
            ]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(null, "0", "CAL 1,old,values 10,old,values"));

            var entries = map.BoardSettings.Calibration!.Split(' ');
            Assert.AreEqual(3, entries.Length);
            Assert.AreEqual("1,0.0000579530,0.0000521360", entries[1]);
            Assert.AreEqual("10,0.0000579530,0.0000521360", entries[2]);
        }

        [TestMethod]
        public void RedetectionRebuildsCalibrationForBoardFormat()
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "TypeJ; sensor; tm; 2"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(null, "0", "CAL 1,0,0,3 2,0,0,3"));
            Assert.AreEqual("CAL 1,0,0,3 2,0,0,2", map.BoardSettings.Calibration);

            map.SetBoard(new TestBoard(null, "0", "CAL 1,old,values 2,old,values"));
            StringAssert.Contains(map.BoardSettings.Calibration!, "2,0.0000579530,0.0000521360");

            map.SetBoard(new TestBoard(null, "0", "CAL 1,0,0,3 2,0,0,3"));
            Assert.AreEqual("CAL 1,0,0,3 2,0,0,2", map.BoardSettings.Calibration);
        }

        [TestMethod]
        [DataRow("1")]
        [DataRow("2")]
        public void RtdDefaultsFollowDetectedSubtype(string subtype)
        {
            var conf = new IOconfFile(["Map; 1234567890; tm", "Pt1000; sensor; tm; 2; 1.2"]);
            var map = conf.GetMap().Single();
            map.SetBoard(new TestBoard(null, subtype, "CAL 2,0,0,8 1,0,0,9"));
            Assert.AreEqual("CAL 2,1.2,0,9 1,0,0,8", map.BoardSettings.Calibration);
        }

        private sealed class TestBoard : Board
        {
            public TestBoard(string? version, string? subtype, string? calibration) : base("test", null)
            {
                SerialNumber = "1234567890";
                SoftwareVersion = version;
                SubProductType = subtype;
                Calibration = calibration;
            }
        }
    }
}
