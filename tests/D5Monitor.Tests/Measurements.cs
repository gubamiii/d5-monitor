using D5Monitor.Core;
using System.Diagnostics;
using System.Globalization;

namespace D5Monitor.Tests;

internal static partial class Program
{
    // Optional repeatable local measurements. Use the same binaries, fixtures and machine for comparisons.
    static void MeasurePerformance()
    {
        static void Sample(string title, int n, Action run)
        {
            for (int i = 0; i < 10; i++) run();
            var times = new double[7];
            var allocations = new long[times.Length];
            for (int k = 0; k < times.Length; k++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < n; i++) run();
                times[k] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / n;
                allocations[k] = (GC.GetAllocatedBytesForCurrentThread() - before) / n;
            }
            Array.Sort(times);
            Array.Sort(allocations);
            Console.WriteLine(FormattableString.Invariant($"{title}: {times[3]:F2} us, {allocations[3]} B/iteration"));
        }
        var p = Fixture(Mode.Shared);
        p.Expected.Clear();
        var catalog = new AccountList(1, Enumerable.Range(1, 200).Select(i =>
            new Account($"a{i}", $"Account {i}", i.ToString(CultureInfo.InvariantCulture))).ToList()).Check();
        var fleet = new Fleet();
        string dir = Directory.CreateDirectory(p.Dir(Place.Exchange)).FullName;
        for (int i = 1; i <= 50; i++)
        {
            var id = Guid.NewGuid();
            var pulse = new Pulse(1, id, 1, $"Name {i}", $"PC {i}", Epoch,
                Observation.Active, [new($"a{i}", Epoch, false)]);
            p.Expected.Add(new(id, pulse.PC));
            fleet.Receive(pulse, Epoch);
            JsonFile.Write(Path.Combine(dir, pulse.Node.FileName), pulse);
        }
        var nodes = fleet.Views(Epoch, 20);
        Sample("board-200-50", 200, () => Eq(150, StatusEngine.Calculate(p, catalog, nodes, Epoch).Available));
        var exchange = new Exchange(p, 1, null);
        Sample("local-share-50", 5, () => { fleet.Begin(); exchange.ReadPeers(fleet, Epoch); });
        Eq(50, fleet.Views(Epoch, 20).Count(x => x.Fresh));

        var proc = Editor();
        for (int i = 0; i < 1000; i++)
            Log(p, proc with { Pid = 21000 + i }, "", Epoch.AddDays(-1));
        Log(p, proc, Meta(proc.Pid) + Success());
        using var idle = Source(p, []);
        Sample("idle-1000", 10, () => True(!idle.Read(Epoch).Failed));
        using var active = Source(p, [proc]);
        Sample("active-1000", 10, () => Eq(UserA, active.Read(Epoch).Detected.Single().Id));
        // All configured paths are in the fixture. The second probe exercises the supported
        // editor names with a synthetic location, without starting Render or reading its files.
        p.Render = Path.Combine(Path.GetDirectoryName(p.Render)!, "D5MonitorTestNobody.exe");
        p.Launcher = Path.Combine(Path.GetDirectoryName(p.Render)!, "D5MonitorTestBackground.exe");
        Sample("process-custom", 10, () => Eq(0, ProcessProbe.Scan(p).Processes.Count));
        p.Render = Path.Combine(Path.GetDirectoryName(p.Render)!, "d5_launcher.exe");
        Sample("process-editor", 10, () => Eq(0, ProcessProbe.Scan(p).Processes.Count));
    }
}
