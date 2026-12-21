using System;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CA_DataUploaderLib;
using CA_DataUploaderLib.IOconf;
using Microsoft.Extensions.Time.Testing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace UnitTests
{
    [TestClass]
    public class CalibrationProtocolTests
    {
        [TestMethod]
        public async Task SendsSaveAndLeavesFollowingLinesForNormalReadLoop()
        {
            var portName = RpiVersion.IsWindows() ? "COM3" : "/dev/USB1-2-3";
            var mapName = RpiVersion.IsWindows() ? "COM3" : "USB1-2-3";
            var conf = new IOconfFile([$"Map; {mapName}; tm", "TypeJ; sensor; tm; 1"]);
            var connection = new TestConnection();
            var manager = new Mock<MCUBoard.IConnectionManager>();
            manager.Setup(m => m.NewConnection(portName, It.IsAny<int>(), It.IsAny<bool>())).Returns(connection);
            var logger = new Mock<ILog>();
            var dependencies = new MCUBoard.Dependencies(TimeProvider.System, logger.Object, manager.Object);
            var mapper = new SerialNumberMapper(conf);

            await mapper.DetectDevices([portName], dependencies, conf);

            var board = (MCUBoard)mapper.McuBoards.Single();
            CollectionAssert.AreEqual(new[] { "Serial", "CAL 1,0,0,2", "CAL w" }, connection.Writes);
            Assert.AreEqual("CAL 1,0,0,2", board.UpdatedCalibration);
            var flash = await board.SafeReadLine(CancellationToken.None);
            Assert.AreEqual("CAL w success", flash);
            Assert.IsTrue(board.HandleCalibrationResponse(flash));
            Assert.AreEqual("1,2", await board.SafeReadLine(CancellationToken.None));
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task IgnoresSensorLinesWhileWaitingForPortResponses()
        {
            var connection = new TestConnection {
                Calibration = "CAL 1,0,0,3 2,0,0,3",
                Response = "1,2\nCAL 2 success\n3,4\nCAL 1 success\nCAL w success\n5,6\n"
            };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; first; tm; 1", connection, extraRow: "TypeJ; second; tm; 2");
            var board = (MCUBoard)mapper.McuBoards.Single();
            Assert.AreEqual("CAL 1,0,0,2 2,0,0,2", board.UpdatedCalibration);
            Assert.AreEqual("CAL w success", await board.SafeReadLine(CancellationToken.None));
            Assert.AreEqual("5,6", await board.SafeReadLine(CancellationToken.None));
            logger.Verify(l => l.LogInfo(LogID.A, It.Is<string>(s => s.Contains("Unexpected board response")), It.IsAny<string?>()), Times.Never);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task DoesNotSendCalibrationWhenModernSettingsAlreadyMatch()
        {
            var portName = RpiVersion.IsWindows() ? "COM3" : "/dev/USB1-2-3";
            var mapName = RpiVersion.IsWindows() ? "COM3" : "USB1-2-3";
            var conf = new IOconfFile([$"Map; {mapName}; tm", "TypeK; sensor; tm; 1"]);
            var connection = new TestConnection();
            var manager = new Mock<MCUBoard.IConnectionManager>();
            manager.Setup(m => m.NewConnection(portName, It.IsAny<int>(), It.IsAny<bool>())).Returns(connection);
            var mapper = new SerialNumberMapper(conf);

            await mapper.DetectDevices([portName], new(TimeProvider.System, Mock.Of<ILog>(), manager.Object), conf);

            CollectionAssert.AreEqual(new[] { "Serial" }, connection.Writes);
            await ((MCUBoard)mapper.McuBoards.Single()).SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task DisconnectsUnsupportedBoardBeforeSendingCalibration()
        {
            var (mapper, conf, connection, _, _) = await Detect("Pt100; sensor; tm; 1; 0");
            CollectionAssert.AreEqual(new[] { "Serial" }, connection.Writes);
            Assert.IsNull(conf.GetMap().Single().Board);
            Assert.IsFalse(connection.IsOpen);
        }

        [TestMethod]
        public async Task ReportsPerPortFailureAndContinuesWithFlashResponse()
        {
            var connection = new TestConnection { Response = "CAL 1 failed\r\nCAL w failed\r\n1,2\n" };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection);
            var board = (MCUBoard)mapper.McuBoards.Single();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("CAL 1 failed"))), Times.Once);
            Assert.AreEqual("CAL 1,0,0,3", board.UpdatedCalibration);
            Assert.IsTrue(board.HandleCalibrationResponse(await board.SafeReadLine(CancellationToken.None)));
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("flash write failed"))), Times.Once);
            Assert.AreEqual("1,2", await board.SafeReadLine(CancellationToken.None));
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task MissingPortResponseTimesOut()
        {
            var connection = new TestConnection { Response = "" };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection);
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration responses"))), Times.Once);
            Assert.AreEqual("CAL 1,0,0,3", ((MCUBoard)mapper.McuBoards.Single()).UpdatedCalibration);
            await ((MCUBoard)mapper.McuBoards.Single()).SafeClose(CancellationToken.None);
        }

        [TestMethod]
        [DataRow("success")]
        [DataRow("failed")]
        public async Task LatePortResponseReportsUnchangedCalibration(string result)
        {
            var connection = new TestConnection { Response = "" };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection);
            var board = (MCUBoard)mapper.McuBoards.Single();
            connection.Write($"CAL 1 {result}\n");

            Assert.IsTrue(board.HandleCalibrationResponse(await board.SafeReadLine(CancellationToken.None)));
            Assert.AreEqual("CAL 1,0,0,3", board.UpdatedCalibration);
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains($"CAL 1 {result}") &&
                s.Contains("after the detection wait") && s.Contains("reported calibration was not updated"))), Times.Once);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task MissingFlashResponseTimesOutWithoutDelayingStartup()
        {
            var time = new FakeTimeProvider();
            var connection = new TestConnection { Response = "CAL 1 success\n" };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection, time);
            var board = (MCUBoard)mapper.McuBoards.Single();
            board.StartCalibrationWriteCheck();
            time.Advance(TimeSpan.FromSeconds(4));
            board.CheckCalibrationWriteTimeout();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Never);
            time.Advance(TimeSpan.FromSeconds(2));
            board.CheckCalibrationWriteTimeout();
            board.CheckCalibrationWriteTimeout();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Once);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task FlashConfirmationCancelsTimeout()
        {
            var time = new FakeTimeProvider();
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", time: time);
            var board = (MCUBoard)mapper.McuBoards.Single();
            board.StartCalibrationWriteCheck();
            Assert.IsTrue(board.HandleCalibrationResponse(await board.SafeReadLine(CancellationToken.None)));
            time.Advance(TimeSpan.FromSeconds(5));
            board.CheckCalibrationWriteTimeout();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Never);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ReadLoopHandlesFlashConfirmationBeforeCheckingDeadline(bool reconnect)
        {
            var time = new FakeTimeProvider();
            var connection = new TestConnection { Response = "CAL 1 success\n", ReopenResponse = "CAL w success\nunexpected\n" };
            var (mapper, conf, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection, time);
            var board = (MCUBoard)mapper.McuBoards.Single();
            board.ConfigSettings.MaxMillisecondsWithoutNewValues = 20000;
            board.StartCalibrationWriteCheck();
            if (reconnect)
            {
                var reopen = board.SafeReopen(CancellationToken.None);
                time.Advance(TimeSpan.FromMilliseconds(500));
                Assert.IsTrue((await reopen).Item1);
            }
            else
                connection.Write("CAL w success\nunexpected\n");
            time.Advance(TimeSpan.FromSeconds(6));

            var processed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            logger.Setup(l => l.LogInfo(LogID.B, It.Is<string>(s => s.Contains("Unexpected board response")), It.IsAny<string?>()))
                .Callback(() => processed.TrySetResult());
            using var cmd = new CommandHandler(conf, runCommandLoop: false, time: time, logger: logger.Object);
            var box = new BaseSensorBox(cmd, "temperature", conf.GetTemp());
            using var stop = new CancellationTokenSource();
            var run = box.Run(stop.Token);
            try
            {
                await processed.Task.WaitAsync(TimeSpan.FromSeconds(5));
                logger.Verify(l => l.LogInfo(LogID.A, It.Is<string>(s => s.Contains("Calibration completed")), It.IsAny<string?>()), Times.Once);
                logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Never);
            }
            finally
            {
                stop.Cancel();
                await run.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ReadLoopReportsMissingFlashConfirmation(bool readTimesOut)
        {
            var time = new FakeTimeProvider();
            var connection = new TestConnection { Response = "CAL 1 success\n" };
            var (mapper, conf, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection, time);
            var board = (MCUBoard)mapper.McuBoards.Single();
            board.ConfigSettings.MaxMillisecondsWithoutNewValues = readTimesOut ? 6000 : 20000;
            var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            logger.Setup(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))))
                .Callback(() => reported.TrySetResult());
            using var cmd = new CommandHandler(conf, runCommandLoop: false, time: time, logger: logger.Object);
            var box = new BaseSensorBox(cmd, "temperature", conf.GetTemp());
            using var stop = new CancellationTokenSource();
            var run = box.Run(stop.Token);
            try
            {
                time.Advance(TimeSpan.FromSeconds(6));
                if (!readTimesOut)
                    connection.Write("unexpected\n");
                await reported.Task.WaitAsync(TimeSpan.FromSeconds(5));
                logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Once);
            }
            finally
            {
                stop.Cancel();
                await run.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        [TestMethod]
        public async Task FailedReconnectAttemptsReportMissingFlashConfirmation()
        {
            var connection = new TestConnection { Response = "CAL 1 success\n", FailReopen = true };
            var (mapper, conf, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection);
            var board = (MCUBoard)mapper.McuBoards.Single();
            board.ConfigSettings.MaxMillisecondsWithoutNewValues = 100;
            board.ConfigSettings.SecondsBetweenReopens = 1;
            var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            logger.Setup(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))))
                .Callback(() => reported.TrySetResult());
            using var cmd = new CommandHandler(conf, runCommandLoop: false, logger: logger.Object);
            var box = new BaseSensorBox(cmd, "temperature", conf.GetTemp());
            using var stop = new CancellationTokenSource();
            var run = box.Run(stop.Token);
            try
            {
                await reported.Task.WaitAsync(TimeSpan.FromSeconds(15));
                logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Once);
            }
            finally
            {
                stop.Cancel();
                await run.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        [TestMethod]
        public async Task DelayedNormalReadingDoesNotCauseFalseFlashTimeout()
        {
            var time = new FakeTimeProvider();
            var connection = new TestConnection { Response = "CAL 1 success\n1,2\nCAL w success\n3,4\n" };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection, time);
            var board = (MCUBoard)mapper.McuBoards.Single();

            time.Advance(TimeSpan.FromMinutes(1));
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Never);
            board.StartCalibrationWriteCheck();
            Assert.AreEqual("1,2", await board.SafeReadLine(CancellationToken.None));
            Assert.IsTrue(board.HandleCalibrationResponse(await board.SafeReadLine(CancellationToken.None)));
            Assert.AreEqual("3,4", await board.SafeReadLine(CancellationToken.None));
            time.Advance(TimeSpan.FromSeconds(5));
            board.CheckCalibrationWriteTimeout();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Never);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task FlashResponseDuringPortConfirmationDoesNotStartTimeout()
        {
            var time = new FakeTimeProvider();
            var connection = new TestConnection { Response = "CAL w success\nCAL 1 success\n" };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection, time);
            var board = (MCUBoard)mapper.McuBoards.Single();

            board.StartCalibrationWriteCheck();
            time.Advance(TimeSpan.FromSeconds(5));
            board.CheckCalibrationWriteTimeout();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Never);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task ReconnectKeepsPendingFlashCheckAndAcceptsConfirmation()
        {
            var time = new FakeTimeProvider();
            var connection = new TestConnection { Response = "CAL 1 success\n", ReopenResponse = "CAL w success\n" };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection, time);
            var board = (MCUBoard)mapper.McuBoards.Single();
            board.StartCalibrationWriteCheck();

            var reopen = board.SafeReopen(CancellationToken.None);
            time.Advance(TimeSpan.FromMilliseconds(500));
            Assert.IsTrue((await reopen).Item1);
            board.StartCalibrationWriteCheck();
            Assert.IsTrue(board.HandleCalibrationResponse(await board.SafeReadLine(CancellationToken.None)));
            time.Advance(TimeSpan.FromSeconds(6));
            board.CheckCalibrationWriteTimeout();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Never);
            logger.Verify(l => l.LogInfo(LogID.A, It.Is<string>(s => s.Contains("Calibration completed")), It.IsAny<string?>()), Times.Once);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task ReconnectDoesNotResetPendingFlashDeadline()
        {
            var time = new FakeTimeProvider();
            var connection = new TestConnection { Response = "CAL 1 success\n", ReopenResponse = "1,2\n" };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection, time);
            var board = (MCUBoard)mapper.McuBoards.Single();
            board.StartCalibrationWriteCheck();
            time.Advance(TimeSpan.FromSeconds(4));

            var reopen = board.SafeReopen(CancellationToken.None);
            time.Advance(TimeSpan.FromMilliseconds(500));
            Assert.IsTrue((await reopen).Item1);
            board.StartCalibrationWriteCheck();
            time.Advance(TimeSpan.FromMilliseconds(500));
            board.CheckCalibrationWriteTimeout();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Once);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task FailedReconnectDoesNotCancelPendingFlashCheck()
        {
            var time = new FakeTimeProvider();
            var connection = new TestConnection { Response = "CAL 1 success\n", FailReopen = true };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; sensor; tm; 1", connection, time);
            var board = (MCUBoard)mapper.McuBoards.Single();
            board.StartCalibrationWriteCheck();

            var reopen = board.SafeReopen(CancellationToken.None);
            time.Advance(TimeSpan.FromMilliseconds(500));
            Assert.IsFalse((await reopen).Item1);
            time.Advance(TimeSpan.FromSeconds(5));
            board.CheckCalibrationWriteTimeout();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration flash write"))), Times.Once);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task WaitsForEveryPortAndLeavesNextLineUnread()
        {
            var connection = new TestConnection {
                Calibration = "CAL 1,0,0,3 2,0,0,3",
                Response = "CAL 2 success\nCAL 2 success\nCAL 1 failed\nCAL w success\n1,2\n"
            };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; first; tm; 1", connection, extraRow: "TypeJ; second; tm; 2");
            var board = (MCUBoard)mapper.McuBoards.Single();
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("CAL 1 failed"))), Times.Once);
            Assert.AreEqual("CAL 1,0,0,3 2,0,0,2", board.UpdatedCalibration);
            Assert.AreEqual("CAL w success", await board.SafeReadLine(CancellationToken.None));
            Assert.AreEqual("1,2", await board.SafeReadLine(CancellationToken.None));
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task MissingPortKeepsPreviousCalibrationForThatPort()
        {
            var connection = new TestConnection {
                Calibration = "CAL 1,0,0,3 2,0,0,3",
                Response = "CAL 2 success\n"
            };
            var (mapper, _, _, logger, _) = await Detect("TypeJ; first; tm; 1", connection, extraRow: "TypeJ; second; tm; 2");
            var board = (MCUBoard)mapper.McuBoards.Single();
            Assert.AreEqual("CAL 1,0,0,3 2,0,0,2", board.UpdatedCalibration);
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("Timed out waiting for calibration responses"))), Times.Once);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task PartialConfirmationKeepsUnchangedValuesAsText()
        {
            var connection = new TestConnection {
                Calibration = "CAL 1,old,opaque,value 2,other,opaque,value",
                Response = "CAL 1 failed\nCAL 2 success\n"
            };
            var (mapper, _, _, _, _) = await Detect("TypeJ; first; tm; 1", connection, extraRow: "TypeJ; second; tm; 2");
            var board = (MCUBoard)mapper.McuBoards.Single();
            Assert.AreEqual("CAL 1,old,opaque,value 2,0,0,2", board.UpdatedCalibration);
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        public async Task CurrentBoardReportsPartiallyConfirmedCalibration()
        {
            var connection = new TestConnection {
                Calibration = "CAL 1,old,opaque 2,other,opaque 3,previous,opaque",
                Response = "CAL 1 success\nCAL 2 failed\nCAL 3 success\nCAL w success\n"
            };
            var (mapper, _, _, logger, _) = await Detect("Current; sensor; tm; 1; 100", connection);
            var board = (MCUBoard)mapper.McuBoards.Single();
            CollectionAssert.AreEqual(new[] { "Serial", "CAL 1,20.000000,0 2,60.000000,0 3,60.000000,0", "CAL w" }, connection.Writes);
            Assert.AreEqual("CAL 1,20.000000,0 2,other,opaque 3,60.000000,0", board.UpdatedCalibration);
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("CAL 2 failed"))), Times.Once);
            Assert.AreEqual("CAL w success", await board.SafeReadLine(CancellationToken.None));
            await board.SafeClose(CancellationToken.None);
        }

        [TestMethod]
        [DataRow("CAL", "without port entries")]
        [DataRow("CAL 1,old 1,new", "invalid or duplicate calibration entry '1,new'")]
        [DataRow("CAL 1,old 01,new", "invalid or duplicate calibration entry '01,new'")]
        [DataRow("CAL 0,value", "invalid or duplicate calibration entry '0,value'")]
        public void InvalidPortCalibrationIsRejected(string calibration, string expected)
        {
            var error = Assert.Throws<FormatException>(() => BoardSettings.Default.ParseCalibrationEntries(calibration));
            StringAssert.Contains(error.Message, expected);
        }

        [TestMethod]
        public void GenericCalibrationPortParsingAndPartialMergePreserveOpaqueValues()
        {
            var ports = BoardSettings.Default.ParseCalibrationEntries("CAL 1,0.2,3 2,1.67 3,23.68,2.0,1.1")!;
            var confirmed = new Dictionary<int, string> { [1] = ports[1], [3] = ports[3], [4] = "4,extra" };
            var merged = BoardSettings.Default.MergeConfirmedCalibration("CAL 1,old 2,unchanged 3,previous", confirmed, out var unreported);
            Assert.AreEqual("CAL 1,0.2,3 2,unchanged 3,23.68,2.0,1.1", merged);
            CollectionAssert.AreEquivalent(new[] { 4 }, unreported.ToArray());
            Assert.AreEqual(3, confirmed.Count);
            Assert.IsNull(BoardSettings.Default.MergeConfirmedCalibration("unrecognized", confirmed, out _));
            Assert.IsNull(BoardSettings.Default.ParseCalibrationEntries("other command"));
        }

        [TestMethod]
        public void BoardSettingsCanCustomizeCalibrationProtocol()
        {
            var settings = new CustomCalibrationSettings();
            Assert.AreEqual("SAVE", settings.CalibrationSaveCommand);
            Assert.AreEqual(TimeSpan.FromMilliseconds(123), settings.CalibrationResponseTimeout);
            Assert.AreEqual(TimeSpan.FromSeconds(7), settings.CalibrationSaveTimeout);
            Assert.IsTrue(settings.SupportsCalibrationResponses(null));
            Assert.IsTrue(settings.TryParseCalibrationResponse("ACK 7 ok", out var response));
            Assert.AreEqual(7, response.Port);
            Assert.IsTrue(response.Success);
        }

        [TestMethod]
        [DataRow("TypeJ; sensor; tm; 1")]
        [DataRow("TypeB; sensor; tm; 1")]
        public async Task MissingCalibrationHeaderDisconnectsBoard(string row)
        {
            var connection = new TestConnection { Calibration = null };
            var (_, conf, _, _, _) = await Detect(row, connection);
            CollectionAssert.AreEqual(new[] { "Serial" }, connection.Writes);
            Assert.IsNull(conf.GetMap().Single().Board);
            Assert.IsFalse(connection.IsOpen);
        }

        [TestMethod]
        public async Task LegacyFirmwareStillReceivesSaveWithoutWaiting()
        {
            var connection = new TestConnection { CompileDate = "2026-11-01", Response = "" };
            var (mapper, _, _, logger, time) = await Detect("TypeJ; sensor; tm; 1", connection, new FakeTimeProvider());
            CollectionAssert.AreEqual(new[] { "Serial", "CAL 1,0,0,2", "CAL w" }, connection.Writes);
            ((FakeTimeProvider)time).Advance(TimeSpan.FromSeconds(6));
            logger.Verify(l => l.LogError(LogID.A, It.Is<string>(s => s.Contains("calibration"))), Times.Never);
            await ((MCUBoard)mapper.McuBoards.Single()).SafeClose(CancellationToken.None);
        }

        private static async Task<(SerialNumberMapper mapper, IOconfFile conf, TestConnection connection, Mock<ILog> logger, TimeProvider time)>
            Detect(string row, TestConnection? connection = null, TimeProvider? time = null, string? extraRow = null)
        {
            var portName = RpiVersion.IsWindows() ? "COM3" : "/dev/USB1-2-3";
            var mapName = RpiVersion.IsWindows() ? "COM3" : "USB1-2-3";
            var rows = new List<string> { $"Map; {mapName}; tm", row };
            if (extraRow is not null) rows.Add(extraRow);
            var conf = new IOconfFile(rows);
            connection ??= new TestConnection();
            time ??= TimeProvider.System;
            var manager = new Mock<MCUBoard.IConnectionManager>();
            manager.Setup(m => m.NewConnection(portName, It.IsAny<int>(), It.IsAny<bool>())).Returns(connection);
            var logger = new Mock<ILog>();
            var mapper = new SerialNumberMapper(conf);
            await mapper.DetectDevices([portName], new(time, logger.Object, manager.Object), conf);
            return (mapper, conf, connection, logger, time);
        }

        private sealed class TestConnection : MCUBoard.IConnection
        {
            private Pipe pipe = new();
            private bool opened;
            public List<string> Writes { get; } = [];
            public string CompileDate { get; init; } = "2026-11-02";
            public string? Calibration { get; init; } = "CAL 1,0,0,3";
            public string Response { get; init; } = "CAL 1 success\nCAL w success\n1,2\n";
            public string ReopenResponse { get; init; } = "1,2\n";
            public bool FailReopen { get; init; }
            public int ReadTimeout { get; set; }
            public bool IsOpen { get; private set; }
            public int BaudRate => 115200;
            public Task Open(CancellationToken token)
            {
                if (opened && FailReopen)
                    throw new InvalidOperationException("Reopen failed");
                IsOpen = true;
                if (opened)
                {
                    pipe = new Pipe();
                    Write(ReopenResponse);
                }
                opened = true;
                return Task.CompletedTask;
            }
            public void Close() => IsOpen = false;
            public PipeReader GetPipeReader() => pipe.Reader;
            public void WriteLine(string msg)
            {
                Writes.Add(msg);
                if (msg == "Serial")
                    Write($"Serial Number: 1234567890\nProduct Type: Temperature\nSub Product Type: 0\nCompile Date: {CompileDate}\nSoftware Version: 1.16.0\nPCB version: 5.2\n{(Calibration is null ? "" : $"Calibration: {Calibration}\n")}42\n");
                else if (msg == "CAL w")
                    Write(Response);
            }
            public void Write(string text) => pipe.Writer.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask().GetAwaiter().GetResult();
        }

        private sealed class CustomCalibrationSettings : BoardSettings
        {
            internal override string CalibrationSaveCommand => "SAVE";
            internal override TimeSpan CalibrationResponseTimeout => TimeSpan.FromMilliseconds(123);
            internal override TimeSpan CalibrationSaveTimeout => TimeSpan.FromSeconds(7);
            internal override bool SupportsCalibrationResponses(string? compileDate) => true;
            internal override bool TryParseCalibrationResponse(string line, out CalibrationResponse response)
            {
                var parts = line.Split(' ');
                if (parts.Length == 3 && parts[0] == "ACK" && int.TryParse(parts[1], out var port))
                {
                    response = new CalibrationResponse(port, parts[2] == "ok");
                    return true;
                }
                response = default;
                return false;
            }
        }
    }
}
