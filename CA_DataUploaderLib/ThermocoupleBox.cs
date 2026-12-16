using CA_DataUploaderLib.Extensions;
using CA_DataUploaderLib.Helpers;
using CA_DataUploaderLib.IOconf;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Threading;

namespace CA_DataUploaderLib
{
    public class ThermocoupleBox : BaseSensorBox
    {
        private readonly SensorSample? _rpiGpuSample;
        private readonly SensorSample? _rpiCpuSample;

        public static void RegisterSystemExtensions(IIOconfLoader loader)
        {
            loader.AddLoader(IOconfTemp.TypeKName, IOconfTemp.NewTypeK);
            loader.AddLoader(IOconfTemp.TypeJName, IOconfTemp.NewTypeJ);
            loader.AddLoader("TypeB", (r, l) => IOconfTemp.NewProbe(r, l, "TypeB", 0));
            loader.AddLoader("TypeE", (r, l) => IOconfTemp.NewProbe(r, l, "TypeE", 1));
            loader.AddLoader("TypeN", (r, l) => IOconfTemp.NewProbe(r, l, "TypeN", 4));
            loader.AddLoader("TypeR", (r, l) => IOconfTemp.NewProbe(r, l, "TypeR", 5));
            loader.AddLoader("TypeS", (r, l) => IOconfTemp.NewProbe(r, l, "TypeS", 6));
            loader.AddLoader("TypeT", (r, l) => IOconfTemp.NewProbe(r, l, "TypeT", 7));
            loader.AddLoader("Pt100", (r, l) => IOconfTemp.NewProbe(r, l, "Pt100", 8));
            loader.AddLoader("Pt1000", (r, l) => IOconfTemp.NewProbe(r, l, "Pt1000", 9));
        }

        public ThermocoupleBox(IIOconf ioconf, CommandHandler cmd) : base(cmd, "Temperatures", GetSensors(ioconf)) 
        { // these are disabled / null when RpiTemp is disabled
            _rpiGpuSample = _values.FirstOrDefault(x => IOconfRPiTemp.IsLocalGpuSensor(x.Input));
            _rpiCpuSample = _values.FirstOrDefault(x => IOconfRPiTemp.IsLocalCpuSensor(x.Input));
        }

        protected override List<Task> StartLoops((IOconfMap map, SensorSample.InputBased[] values, DataVectorReader? vectorReader, int boardStateIndexInFullVector)[] boards, CancellationToken token)
        {
            var loops = base.StartLoops(boards, token);
            if (_rpiGpuSample != null && _rpiCpuSample != null && !OperatingSystem.IsWindows() && !RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) 
                loops.Add(ReadRpiTemperaturesLoop(_rpiGpuSample, _rpiCpuSample, token));
            return loops;
        }

        private async Task ReadRpiTemperaturesLoop(SensorSample gpuSample, SensorSample cpuSample, CancellationToken token)
        {
            LowFrequencyLog readError = new(_cmd.Time, "read error");
            var msBetweenReads = 1000; // waiting every second, for higher resolution.
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(msBetweenReads, token);
                    gpuSample.Value = DULutil.ExecuteShellCommand("vcgencmd measure_temp").Replace("temp=", "").Replace("'C", "").ToDouble();
                    cpuSample.Value = DULutil.ExecuteShellCommand("cat /sys/class/thermal/thermal_zone0/temp").ToDouble() / 1000;
                }
                catch (TaskCanceledException ex)
                {
                    if (!token.IsCancellationRequested)
                        CALog.LogErrorAndConsoleLn(LogID.A, ex.ToString());
                }
                catch (Exception ex)
                { 
                    readError.Log((ex, skipMessage) => LogError($"Unexpected error reading rpi temperatures{skipMessage}", ex), ex);
                }
            }
        }

        private void LogError(string message, Exception ex) => _cmd.Logger.LogError(LogID.A, $"{message} - {Title}", ex);


        private static IEnumerable<IOconfInput> GetSensors(IIOconf ioconf)
        {
            var values = ioconf.GetTemp();
            var rpiTemp = ioconf.GetRPiTemp();
            var expandedSensors = rpiTemp.GetDistributedExpandedInputConf(ioconf);
            return values.Concat(expandedSensors);
        }
    }
}
