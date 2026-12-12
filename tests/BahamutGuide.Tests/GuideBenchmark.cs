using BahamutGuide;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    // Opt-in, isolated synthetic workload. Never connect to ACT or open a user's timeline.
    [StructLayout(LayoutKind.Sequential)]
    private struct GuideIo
    {
        internal ulong Reads, Writes, Other, ReadBytes, WrittenBytes, OtherBytes;
    }
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessIoCounters(IntPtr process, out GuideIo counters);

    private static void MeasureGuide(string label, int count, Action run)
    {
        run();
        using (var process = Process.GetCurrentProcess())
        {
            var app = AppDomain.CurrentDomain;
            var elapsed = new Stopwatch();
            for (int trial = 1; trial <= 5; trial++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                GuideIo start, end;
                if (!GetProcessIoCounters(process.Handle, out start)) throw new InvalidOperationException();
                var cpu = process.TotalProcessorTime;
                long allocated = app.MonitoringTotalAllocatedMemorySize;
                elapsed.Restart();
                for (int i = 0; i < count; i++) run();
                elapsed.Stop();
                long bytes = app.MonitoringTotalAllocatedMemorySize - allocated;
                double cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                if (!GetProcessIoCounters(process.Handle, out end)) throw new InvalidOperationException();
                Console.WriteLine("{0} n={1} trial={2} ms={3:F2} cpuMs={4:F2} bytes={5} reads={6} readBytes={7} writes={8}",
                    label, count, trial, elapsed.Elapsed.TotalMilliseconds, cpuMs, bytes,
                    end.Reads - start.Reads, end.ReadBytes - start.ReadBytes, end.Writes - start.Writes);
            }
        }
    }

    private static void BenchmarkGuide()
    {
        AppDomain.MonitoringIsEnabled = true;
        var state = new ArenaState();
        string tail = new string('0', 320);
        string[] rows = {
            "21|time|10000001|Player|1234|Ability|40000001|Enemy|" + tail,
            "22|time|10000002|Player|B5E|Action|40000001|Enemy|" + tail,
            "[12:00:00.000] 15:10000001:Player:ABCD:Ability:" + tail,
            "20|time|40000001|Enemy|26E6|Tenstrike|",
            "27|time|10000005|Member|0000|0000|0028|", "03|time|10000001|Player|"
        };
        MeasureGuide("log", 20000, () => { foreach (var line in rows) state.Observe(line, 100); });
        Check(state.Phase == 7 && state.Targets(101).Single() == 0x10000005, "benchmark log state");

        var settings = Setup("guide-benchmark");
        settings.MapX = settings.MapY = -30000;
        using (var map = new LiveMap(settings))
        {
            MeasureGuide("hidden", 20000, map.Configure);
            map.Preview = true;
            MeasureGuide("map-sample", 20000, map.Configure);
        }

        string xml = "<timeline><zone>Unending Coil</zone><s name='Test'>" +
            string.Concat(Enumerable.Range(0, 86).Select(i =>
                "<t sync='event" + i + "'><i-notice image='guide.png' left='100' top='200' scale='1'/></t>")) +
            "</s></timeline>";
        File.WriteAllText(settings.SourcePath, xml);
        File.WriteAllText(settings.TargetPath, xml);
        using (var png = new Bitmap(384, 384)) png.Save(Path.Combine(Path.GetDirectoryName(settings.SourcePath), "guide.png"), ImageFormat.Png);
        var session = new GuideSession(settings);
        session.CheckSource(settings.SourcePath);
        session.AcceptSource();
        settings.AllowSourceUpdates = true;
        MeasureGuide("source", 40, () => session.CheckSource(settings.SourcePath));
        MeasureGuide("apply-unchanged", 20, () => session.Apply(settings.TargetPath));
        Check(string.IsNullOrEmpty(settings.LastBackup), "unchanged benchmark timeline");
        using (var preview = new GroupPreview())
        {
            var group = session.Current.Groups[0];
            var setting = session.Current.Setting(settings, group);
            BitmapSource last = null;
            int frames = 0;
            Action render = () =>
            {
                var image = preview.Render(session.Current, group, setting, 0, settings.SourcePath, "");
                if (!ReferenceEquals(image, last)) frames++;
                last = image;
            };
            MeasureGuide("preview-cold", 20, () => { preview.Clear(); render(); });
            frames = 0;
            MeasureGuide("preview-static", 100, render);
            Console.WriteLine("New static preview frames across five trials plus warmup: " + frames);
        }
    }
}
