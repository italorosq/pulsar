using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Pulsar.Engine.Transport;

namespace Pulsar.Sim;

/// <summary>
/// A GRBL 1.1 controller on a loopback TCP port: the Pulsar engine connects to it
/// (<see cref="LinkKind.Tcp"/>) exactly as it would to the real board, so every Pulsar routine runs
/// through the real protocol.
/// </summary>
/// <remarks>
/// <para>Modelled: <c>$H</c> (silent cycle, then MPos at the home corner), <c>$X</c>, <c>$$</c>, <c>$#</c>,
/// <c>$G</c>, <c>$I</c>, <c>$J=</c>, G0/G1 (arcs travel straight to their end point), G4, G10 L2/L20,
/// G20/G21, G53, G54, G90/G91, G38.2/G38.3 with <c>[PRB:…]</c>, status with
/// <c>MPos|FS|Ov|Pn|WCO</c>, a counted 128-byte RX buffer, feed overrides, feed hold, cycle start, soft reset (ALARM:3 when it stops motion),
/// a 16-block planner, and ALARM:4/5 on probe misuse.</para>
/// <para>The probe input is shared by the side probe and the tool on the touch plate, as on the real
/// machine. Whichever reaches its surface first triggers it.</para>
/// <para>Time runs at <see cref="TimeScale"/> times real speed; 0 completes every move at once.</para>
/// </remarks>
public sealed class SimulatedGrbl : IDisposable
{
    private const string Banner = "Grbl 1.1h ['$' for help]";
    private const int PlannerBlocks = 16;

    private readonly TcpListener _listener;
    private readonly Thread _acceptThread;
    private readonly Thread _worker;
    private readonly BlockingCollection<string> _lines = new();
    private readonly object _sync = new();
    private readonly object _writeLock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Segment> _timeline = new();
    private readonly Random _random;
    private readonly List<string> _received = new();
    private readonly List<string> _crashes = new();

    private volatile bool _running = true;
    private TcpClient? _client;
    private NetworkStream? _stream;

    // Machine state, all under _sync.
    private double _x, _y, _z;          // settled position (end of the timeline when it is empty)
    private double _wcoX, _wcoY, _wcoZ;
    private bool _absolute = true;
    private double _unitScale = 1;
    private double _feed = 300;
    private bool _alarm = true;
    private bool _homing;
    private long _generation;
    private bool _held;
    private double _heldVirtualMs;
    private double _holdRealStartMs;
    private double _pausedTotalMs;
    private bool _jogging;
    private int _motionMode;
    private PendingFault? _fault;
    private (double X, double Y, double Z, bool Touched) _lastProbe;
    private readonly ConcurrentQueue<int> _rxLines = new();
    private int _rxBytes;
    private int _rxOverflows;
    private int _rxPeak;
    private int _feedOverride = 100;

    public SimulatedGrbl(SimWorkpiece? workpiece = null, int seed = 1234)
    {
        Workpiece = workpiece ?? new SimWorkpiece();
        _random = new Random(seed);

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _acceptThread = new Thread(Serve) { IsBackground = true, Name = "SimulatedGrbl.Accept" };
        _acceptThread.Start();
        _worker = new Thread(Work) { IsBackground = true, Name = "SimulatedGrbl.Planner" };
        _worker.Start();
    }

    public int Port { get; }

    public SimWorkpiece Workpiece { get; }

    // ---------------------------------------------------------------- configuration

    /// <summary>Speed of simulated time; 0 = every move completes instantly.</summary>
    public double TimeScale { get; set; }

    /// <summary>Duration of the homing cycle at TimeScale 1 (ms).</summary>
    public int HomingMs { get; set; } = 1500;

    public double TravelX { get; set; } = 450;
    public double TravelY { get; set; } = 450;
    public double TravelZ { get; set; } = 80;
    public double PullOffMm { get; set; } = 1;

    public double RapidXY { get; set; } = 3000;
    public double RapidZ { get; set; } = 1000;

    /// <summary>Z deceleration used for the probe overshoot past the trigger point (mm/s²).</summary>
    public double ZAccel { get; set; } = 100;

    /// <summary>Is the side probe mounted? Its tip sits at spindle + offset.</summary>
    public bool SideProbeMounted { get; set; } = true;
    public double ProbeOffsetX { get; set; } = 35;
    public double ProbeOffsetY { get; set; }

    /// <summary>How far the side-probe tip hangs below the spindle nose (MPos Z reference).</summary>
    public double ProbeTipBelowMm { get; set; } = 3;

    /// <summary>Spring travel of the side-probe stem; pressing further than this is a crash.</summary>
    public double ProbeSpringTravelMm { get; set; } = 1.5;

    /// <summary>A tool is in the collet.</summary>
    public bool ToolInstalled { get; set; }

    /// <summary>How far the tool tip sticks out below the spindle nose.</summary>
    public double ToolStickoutMm { get; set; } = 20;

    /// <summary>The touch plate lies on the copper with its clip on the tool.</summary>
    public bool PlateClipped { get; set; }
    public double PlateThicknessMm { get; set; } = 1.5;

    /// <summary>
    /// "Map with the tool": a clip on the tool and the copper wired to the probe input, no plate.
    /// The input triggers when the tool tip touches copper; off the board (bed) nothing conducts.
    /// </summary>
    public bool CopperClipped { get; set; }

    /// <summary>Deepest the tool tip was pushed into the copper by a probe's deceleration (mm).</summary>
    public double MaxToolPressMm { get; private set; }

    /// <summary>The probe input reads triggered no matter what (stuck switch, swarf).</summary>
    public bool StuckProbe { get; set; }

    /// <summary>Gaussian noise of each contact, mm (σ).</summary>
    public double NoiseMm { get; set; }

    /// <summary>Every line received, in order.</summary>
    public IReadOnlyList<string> Received { get { lock (_received) return _received.ToArray(); } }

    /// <summary>Moves that pushed the side-probe tip into the surface beyond its spring travel.</summary>
    public IReadOnlyList<string> Crashes { get { lock (_crashes) return _crashes.ToArray(); } }

    /// <summary>Os comandos de tempo real recebidos, em ordem: "!", "~" e "reset".</summary>
    public IReadOnlyList<string> RealtimeLog { get { lock (_realtime) return _realtime.ToArray(); } }

    private readonly List<string> _realtime = new();

    public int SoftResetCount { get; private set; }
    public int FeedHoldCount { get; private set; }

    /// <summary>Current machine position (MPos).</summary>
    public (double X, double Y, double Z) MachinePosition
    {
        get { lock (_sync) return PositionAt(VirtualNow()); }
    }

    public (double X, double Y, double Z) WorkOffset
    {
        get { lock (_sync) return (_wcoX, _wcoY, _wcoZ); }
    }

    public bool IsAlarm { get { lock (_sync) return _alarm; } }

    /// <summary>Tamanho do buffer de recepção da GRBL (bytes), para conferir a contagem de caracteres.</summary>
    public int RxBufferBytes { get; set; } = 128;

    /// <summary>Quantas vezes o host mandou mais bytes do que cabiam no buffer de recepção.</summary>
    public int RxOverflows => Volatile.Read(ref _rxOverflows);

    /// <summary>O maior volume de bytes pendentes no buffer de recepção já visto.</summary>
    public int RxPeakBytes => Volatile.Read(ref _rxPeak);

    /// <summary>Override de avanço atual (10–200%), mudado pelos bytes 0x90–0x94.</summary>
    public int FeedOverride { get { lock (_sync) return _feedOverride; } }

    /// <summary>
    /// Como a GRBL 1.1: um alarme reinicia o controlador, descarta as linhas pendentes e manda o banner
    /// de novo. Desligado, o alarme só trava (as linhas pendentes ficam sem resposta).
    /// </summary>
    public bool ResetAfterAlarm { get; set; }

    /// <summary>Onde o motor conecta para falar com este simulador (TCP local).</summary>
    public LinkSettings ConnectionSettings() => LinkSettings.Tcp(IPAddress.Loopback.ToString(), Port);

    // ---------------------------------------------------------------- fault injection

    /// <summary>The next line matching <paramref name="match"/> is answered with <c>error:code</c>.</summary>
    public void FailNext(Func<string, bool> match, int code) =>
        _fault = new PendingFault(match, code, AlarmInstead: false);

    /// <summary>The next line matching <paramref name="match"/> raises <c>ALARM:code</c> instead of running.</summary>
    public void AlarmOn(Func<string, bool> match, int code) =>
        _fault = new PendingFault(match, code, AlarmInstead: true);

    /// <summary>GRBL alarms on its own right now (a limit switch, say).</summary>
    public void TriggerAlarm(int code)
    {
        lock (_sync)
        {
            StopMotionLocked();
            _alarm = true;
        }

        RaiseAlarm(code);
    }

    /// <summary>Manda o ALARM e, com <see cref="ResetAfterAlarm"/>, reinicia como a GRBL real.</summary>
    private void RaiseAlarm(int code)
    {
        if (ResetAfterAlarm)
        {
            lock (_sync)
            {
                _generation++;
                while (_lines.TryTake(out _)) { }
                ClearRx();
            }
        }

        Send($"ALARM:{code}");

        if (ResetAfterAlarm)
        {
            Send(Banner);
            Send(GrblProtocolText.AlarmLock);
        }
    }

    private void ClearRx()
    {
        while (_rxLines.TryDequeue(out _)) { }
        Interlocked.Exchange(ref _rxBytes, 0);
    }

    /// <summary>The USB cable is pulled.</summary>
    public void DropConnection()
    {
        try { _client?.Close(); } catch { /* already closed */ }
    }

    // ---------------------------------------------------------------- probe physics

    /// <summary>
    /// The spindle Z at which the probe input triggers when the spindle is at (x, y), or null if no
    /// probing element is present.
    /// </summary>
    public double? TriggerZ(double x, double y)
    {
        double? best = null;

        if (SideProbeMounted)
        {
            double z = Workpiece.SurfaceZ(x + ProbeOffsetX, y + ProbeOffsetY) + ProbeTipBelowMm;
            best = z;
        }

        if (ToolInstalled && PlateClipped)
        {
            double z = Workpiece.SurfaceZ(x, y) + PlateThicknessMm + ToolStickoutMm;
            best = best is null ? z : Math.Max(best.Value, z);
        }

        if (ToolInstalled && CopperClipped && Workpiece.IsOnBoard(x, y))
        {
            double z = Workpiece.CopperZ(x, y) + ToolStickoutMm;
            best = best is null ? z : Math.Max(best.Value, z);
        }

        return best;
    }

    private bool PinTriggeredAt((double X, double Y, double Z) p)
    {
        if (StuckProbe) return true;
        double? trigger = TriggerZ(p.X, p.Y);
        return trigger is not null && p.Z <= trigger.Value + 1e-9;
    }

    // ---------------------------------------------------------------- network

    private void Serve()
    {
        while (_running)
        {
            try
            {
                if (!_listener.Pending())
                {
                    Thread.Sleep(15);
                    continue;
                }

                var client = _listener.AcceptTcpClient();
                client.NoDelay = true;
                _client = client;
                _stream = client.GetStream();
                ClearRx();
                Send(Banner);
                if (IsAlarm) Send(GrblProtocolText.AlarmLock);
                ReadLoop(_stream);
            }
            catch (Exception)
            {
                if (!_running) return;
            }
        }
    }

    private void ReadLoop(Stream stream)
    {
        var line = new StringBuilder();
        while (_running)
        {
            int b = stream.ReadByte();
            if (b < 0) return;

            switch (b)
            {
                case '?':
                    SendStatus();
                    continue;
                case '!':
                    lock (_realtime) _realtime.Add("!");
                    FeedHold();
                    continue;
                case '~':
                    lock (_realtime) _realtime.Add("~");
                    CycleStart();
                    continue;
                case 0x18:
                    lock (_realtime) _realtime.Add("reset");
                    line.Clear();
                    SoftReset();
                    continue;
                case 0x85:
                    JogCancel();
                    continue;
                case >= 0x90 and <= 0x94:
                    lock (_sync)
                    {
                        _feedOverride = b switch
                        {
                            0x90 => 100,
                            0x91 => Math.Min(200, _feedOverride + 10),
                            0x92 => Math.Max(10, _feedOverride - 10),
                            0x93 => Math.Min(200, _feedOverride + 1),
                            _ => Math.Max(10, _feedOverride - 1),
                        };
                    }

                    continue;
                case >= 0x80:
                    continue; // os outros overrides: aceitos, não modelados
                case '\n':
                case '\r':
                    if (line.Length > 0)
                    {
                        int raw = line.Length + 1;
                        _rxLines.Enqueue(raw);
                        int pending = Interlocked.Add(ref _rxBytes, raw);
                        if (pending > RxBufferBytes) Interlocked.Increment(ref _rxOverflows);
                        if (pending > Volatile.Read(ref _rxPeak)) Volatile.Write(ref _rxPeak, pending);
                        string text = line.ToString().Trim();
                        line.Clear();
                        lock (_received) _received.Add(text);
                        _lines.Add(text);
                    }
                    continue;
                default:
                    line.Append((char)b);
                    continue;
            }
        }
    }

    private void Send(string text)
    {
        // A resposta libera a linha no buffer de recepção antes de chegar ao host.
        if ((text == "ok" || text.StartsWith("error:", StringComparison.Ordinal)) && _rxLines.TryDequeue(out int freed))
        {
            Interlocked.Add(ref _rxBytes, -freed);
        }

        var stream = _stream;
        if (stream is null) return;
        try
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text + "\r\n");
            lock (_writeLock)
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
        }
        catch (Exception)
        {
            // A dropped link looks like a failed write.
        }
    }

    // ---------------------------------------------------------------- real-time commands

    private void SendStatus()
    {
        string text;
        lock (_sync)
        {
            if (_homing) return; // GRBL answers nothing during the homing cycle

            double now = VirtualNow();
            var p = PositionAt(now);
            bool moving = now < TimelineEnd();
            string state = _alarm ? "Alarm"
                : _held ? "Hold:0"
                : moving ? (_jogging ? "Jog" : "Run")
                : "Idle";
            double feed = moving && !_held ? _feed : 0;

            var sb = new StringBuilder();
            sb.Append('<').Append(state)
              .Append("|MPos:").Append(Fmt(p.X)).Append(',').Append(Fmt(p.Y)).Append(',').Append(Fmt(p.Z))
              .Append("|FS:").Append(Fmt(feed)).Append(",0")
              .Append("|Ov:").Append(_feedOverride.ToString(CultureInfo.InvariantCulture)).Append(",100,100");
            if (PinTriggeredAt(p)) sb.Append("|Pn:P");
            sb.Append("|WCO:").Append(Fmt(_wcoX)).Append(',').Append(Fmt(_wcoY)).Append(',').Append(Fmt(_wcoZ))
              .Append('>');
            text = sb.ToString();
        }

        Send(text);
    }

    private void FeedHold()
    {
        FeedHoldCount++;
        lock (_sync)
        {
            if (_alarm || _held) return;
            if (VirtualNow() >= TimelineEnd()) return;
            _heldVirtualMs = VirtualNow();
            _holdRealStartMs = _clock.Elapsed.TotalMilliseconds;
            _held = true;
        }
    }

    private void CycleStart()
    {
        lock (_sync)
        {
            if (!_held) return;
            _pausedTotalMs += _clock.Elapsed.TotalMilliseconds - _holdRealStartMs;
            _held = false;
        }
    }

    private void JogCancel()
    {
        lock (_sync)
        {
            if (!_jogging) return;
            StopMotionLocked();
        }
    }

    private void SoftReset()
    {
        SoftResetCount++;
        bool alarmed;
        lock (_sync)
        {
            // A completed feed hold has already brought the axes to rest: GRBL keeps its position.
            bool moving = _homing || (!_held && VirtualNow() < TimelineEnd());
            StopMotionLocked();
            _generation++;
            _homing = false;
            while (_lines.TryTake(out _)) { }
            ClearRx();
            _absolute = true;
            _unitScale = 1;
            if (moving) _alarm = true;
            alarmed = _alarm;
            if (moving) Send("ALARM:3");
        }

        Send(Banner);
        if (alarmed) Send(GrblProtocolText.AlarmLock);
    }

    /// <summary>Truncates the timeline at the current position and releases a hold.</summary>
    private void StopMotionLocked()
    {
        var p = PositionAt(VirtualNow());
        _timeline.Clear();
        _x = p.X; _y = p.Y; _z = p.Z;
        if (_held)
        {
            _pausedTotalMs += _clock.Elapsed.TotalMilliseconds - _holdRealStartMs;
            _held = false;
        }

        _jogging = false;
    }

    // ---------------------------------------------------------------- timeline

    private readonly record struct Segment(
        double X0, double Y0, double Z0, double X1, double Y1, double Z1, double T0, double T1);

    private sealed record PendingFault(Func<string, bool> Match, int Code, bool AlarmInstead);

    private double VirtualNow() =>
        _held ? _heldVirtualMs : _clock.Elapsed.TotalMilliseconds - _pausedTotalMs;

    private double TimelineEnd() => _timeline.Count == 0 ? 0 : _timeline[^1].T1;

    private (double X, double Y, double Z) PositionAt(double now)
    {
        // Drop segments that are over; the settled position follows them.
        while (_timeline.Count > 0 && _timeline[0].T1 <= now)
        {
            var done = _timeline[0];
            _timeline.RemoveAt(0);
            if (_timeline.Count == 0)
            {
                _x = done.X1; _y = done.Y1; _z = done.Z1;
            }
        }

        if (_timeline.Count == 0) return (_x, _y, _z);

        var s = _timeline[0];
        if (now <= s.T0) return (s.X0, s.Y0, s.Z0);
        double f = (now - s.T0) / (s.T1 - s.T0);
        return (s.X0 + (s.X1 - s.X0) * f, s.Y0 + (s.Y1 - s.Y0) * f, s.Z0 + (s.Z1 - s.Z0) * f);
    }

    /// <summary>Where the last planned move ends.</summary>
    private (double X, double Y, double Z) PlannedEnd() =>
        _timeline.Count == 0 ? (_x, _y, _z) : (_timeline[^1].X1, _timeline[^1].Y1, _timeline[^1].Z1);

    private void PlanMove(double x, double y, double z, double feedMmMin, bool checkCrash = true)
    {
        var from = PlannedEnd();
        double dist = Math.Sqrt(Sq(x - from.X) + Sq(y - from.Y) + Sq(z - from.Z));
        if (checkCrash) CheckCrash(from, (x, y, z));
        if (dist < 1e-9) return;

        double now = VirtualNow();
        double start = Math.Max(now, TimelineEnd());
        double duration = TimeScale <= 0 ? 0 : dist / Math.Max(feedMmMin, 1) * 60_000 / TimeScale;
        if (duration <= 0)
        {
            // Instant: no segment, the position jumps (the planner stays empty).
            _timeline.Clear();
            _x = x; _y = y; _z = z;
            return;
        }

        _timeline.Add(new Segment(from.X, from.Y, from.Z, x, y, z, start, start + duration));
    }

    private void CheckCrash((double X, double Y, double Z) a, (double X, double Y, double Z) b)
    {
        if (!SideProbeMounted) return;
        double len = Math.Sqrt(Sq(b.X - a.X) + Sq(b.Y - a.Y) + Sq(b.Z - a.Z));
        int steps = Math.Max(1, (int)Math.Ceiling(len / 0.5));
        for (int i = 0; i <= steps; i++)
        {
            double f = (double)i / steps;
            double x = a.X + (b.X - a.X) * f, y = a.Y + (b.Y - a.Y) * f, z = a.Z + (b.Z - a.Z) * f;
            double tip = z - ProbeTipBelowMm;
            double surface = Workpiece.SurfaceZ(x + ProbeOffsetX, y + ProbeOffsetY);
            if (tip < surface - ProbeSpringTravelMm)
            {
                lock (_crashes)
                {
                    _crashes.Add(string.Create(CultureInfo.InvariantCulture,
                        $"apalpador {surface - tip:0.###} mm abaixo da superfície em X{x:0.###} Y{y:0.###}"));
                }

                return;
            }
        }
    }

    /// <summary>Blocks the planner thread until all planned motion is over (or a reset cancels it).</summary>
    private bool WaitMotionDone(long generation)
    {
        while (_running)
        {
            lock (_sync)
            {
                if (_generation != generation) return false;
                if (VirtualNow() >= TimelineEnd()) { PositionAt(VirtualNow()); return true; }
            }

            Thread.Sleep(2);
        }

        return false;
    }

    private bool WaitPlannerRoom(long generation)
    {
        while (_running)
        {
            lock (_sync)
            {
                if (_generation != generation) return false;
                PositionAt(VirtualNow());
                if (_timeline.Count < PlannerBlocks) return true;
            }

            Thread.Sleep(2);
        }

        return false;
    }

    // ---------------------------------------------------------------- line protocol

    private void Work()
    {
        while (_running)
        {
            string line;
            try
            {
                if (!_lines.TryTake(out line!, 50)) continue;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            try
            {
                Handle(line);
            }
            catch (Exception)
            {
                Send("error:1");
            }
        }
    }

    private void Handle(string raw)
    {
        string line = StripComments(raw).ToUpperInvariant().Replace(" ", string.Empty);
        long generation;
        lock (_sync) generation = _generation;

        if (line.Length == 0) { Send("ok"); return; }

        var fault = _fault;
        if (fault is not null && fault.Match(raw))
        {
            _fault = null;
            if (fault.AlarmInstead)
            {
                TriggerAlarm(fault.Code);
            }
            else
            {
                Send($"error:{fault.Code}");
            }

            return;
        }

        if (line.StartsWith('$'))
        {
            HandleSystem(line, generation);
            return;
        }

        lock (_sync)
        {
            if (_alarm) { Send("error:9"); return; }
        }

        HandleGCode(line, generation);
    }

    private void HandleSystem(string line, long generation)
    {
        switch (line)
        {
            case "$H":
                DoHoming(generation);
                return;
            case "$X":
                lock (_sync) _alarm = false;
                Send("[MSG:Caution: Unlocked]");
                Send("ok");
                return;
            case "$$":
                foreach (var setting in new[]
                         {
                             "$22=1", "$23=0", Inv($"$27={PullOffMm:0.000}"),
                             Inv($"$110={RapidXY:0.000}"), Inv($"$111={RapidXY:0.000}"), Inv($"$112={RapidZ:0.000}"),
                             Inv($"$130={TravelX:0.000}"), Inv($"$131={TravelY:0.000}"), Inv($"$132={TravelZ:0.000}"),
                         })
                {
                    Send(setting);
                }

                Send("ok");
                return;
            case "$#":
                (double X, double Y, double Z, bool Touched) probe;
                double wx, wy, wz;
                lock (_sync) { probe = _lastProbe; wx = _wcoX; wy = _wcoY; wz = _wcoZ; }
                Send($"[G54:{Fmt(wx)},{Fmt(wy)},{Fmt(wz)}]");
                foreach (string cs in new[] { "G55", "G56", "G57", "G58", "G59", "G28", "G30" })
                {
                    Send($"[{cs}:0.000,0.000,0.000]");
                }

                Send("[G92:0.000,0.000,0.000]");
                Send("[TLO:0.000]");
                Send($"[PRB:{Fmt(probe.X)},{Fmt(probe.Y)},{Fmt(probe.Z)}:{(probe.Touched ? 1 : 0)}]");
                Send("ok");
                return;
            case "$G":
                Send(_absolute ? "[GC:G0 G54 G17 G21 G90 G94 M5 M9 T0 F0 S0]" : "[GC:G0 G54 G17 G21 G91 G94 M5 M9 T0 F0 S0]");
                Send("ok");
                return;
            case "$I":
                Send("[VER:1.1h.20190825:Pulsar SIM]");
                Send("[OPT:VPH,15,128]");
                Send("ok");
                return;
        }

        if (line.StartsWith("$J=", StringComparison.Ordinal))
        {
            lock (_sync)
            {
                if (_alarm) { Send("error:9"); return; }
            }

            var words = Words(line[3..]);
            bool absolute = !words.Any(w => w.Letter == 'G' && w.Value == 91) && words.Any(w => w.Letter == 'G' && w.Value == 90);
            bool machine = words.Any(w => w.Letter == 'G' && w.Value == 53);
            double feed = words.FirstOrDefault(w => w.Letter == 'F').Value;
            if (feed <= 0) { Send("error:22"); return; }

            lock (_sync)
            {
                var target = Target(words, absolute, machine);
                _jogging = true;
                PlanMove(target.X, target.Y, target.Z, feed);
            }

            Send("ok");
            return;
        }

        // Every other $ command (settings writes, $N, $C, …) is accepted and ignored.
        Send("ok");
    }

    private void DoHoming(long generation)
    {
        lock (_sync)
        {
            _homing = true;
            _timeline.Clear();
        }

        int wait = TimeScale <= 0 ? 0 : (int)(HomingMs / TimeScale);
        var until = _clock.Elapsed.TotalMilliseconds + wait;
        while (_running && _clock.Elapsed.TotalMilliseconds < until)
        {
            lock (_sync) if (_generation != generation) return;
            Thread.Sleep(5);
        }

        lock (_sync)
        {
            if (_generation != generation) return;
            _homing = false;
            _alarm = false;
            _x = -PullOffMm; _y = -PullOffMm; _z = -PullOffMm;
        }

        Send("ok");
    }

    private void HandleGCode(string line, long generation)
    {
        var words = Words(line);
        if (words.Count == 0) { Send("error:1"); return; }

        bool machineCoords = false;
        bool absolute;
        double? dwell = null;
        int? probeCode = null;
        int motion = -1;
        bool setOffset = false;
        int l = 0;

        foreach (var w in words)
        {
            switch (w.Letter)
            {
                case 'G':
                    double g = w.Value;
                    if (Is(g, 0) || Is(g, 1) || Is(g, 2) || Is(g, 3)) motion = (int)Math.Round(g);
                    else if (Is(g, 4)) dwell = 0;
                    else if (Is(g, 10)) setOffset = true;
                    else if (Is(g, 20)) { lock (_sync) _unitScale = 25.4; }
                    else if (Is(g, 21)) { lock (_sync) _unitScale = 1; }
                    else if (Is(g, 53)) machineCoords = true;
                    else if (Is(g, 90)) { lock (_sync) _absolute = true; }
                    else if (Is(g, 91)) { lock (_sync) _absolute = false; }
                    else if (Is(g, 38.2)) probeCode = 2;
                    else if (Is(g, 38.3)) probeCode = 3;
                    else if (Is(g, 17) || Is(g, 18) || Is(g, 19) || Is(g, 28) || Is(g, 30) || Is(g, 40)
                             || Is(g, 43.1) || Is(g, 49) || (g >= 54 && g <= 59) || Is(g, 61) || Is(g, 80)
                             || Is(g, 91.1) || Is(g, 92) || Is(g, 93) || Is(g, 94))
                    {
                        // accepted, not modelled
                    }
                    else
                    {
                        Send("error:20");
                        return;
                    }

                    break;
                case 'M':
                    double m = w.Value;
                    if (!(Is(m, 0) || Is(m, 1) || Is(m, 2) || Is(m, 30) || Is(m, 3) || Is(m, 4) || Is(m, 5)
                          || Is(m, 7) || Is(m, 8) || Is(m, 9)))
                    {
                        Send("error:20");
                        return;
                    }

                    break;
                case 'F':
                    lock (_sync) _feed = w.Value * _unitScale;
                    break;
                case 'L':
                    l = (int)w.Value;
                    break;
                case 'P':
                    if (dwell is not null) dwell = w.Value;
                    break;
            }
        }

        lock (_sync) absolute = _absolute;

        if (setOffset)
        {
            lock (_sync)
            {
                var p = PlannedEnd();
                double? X = Axis(words, 'X'), Y = Axis(words, 'Y'), Z = Axis(words, 'Z');
                if (l == 20)
                {
                    if (X is not null) _wcoX = p.X - X.Value * _unitScale;
                    if (Y is not null) _wcoY = p.Y - Y.Value * _unitScale;
                    if (Z is not null) _wcoZ = p.Z - Z.Value * _unitScale;
                }
                else if (l == 2)
                {
                    if (X is not null) _wcoX = X.Value * _unitScale;
                    if (Y is not null) _wcoY = Y.Value * _unitScale;
                    if (Z is not null) _wcoZ = Z.Value * _unitScale;
                }
                else
                {
                    Send("error:20");
                    return;
                }
            }

            Send("ok");
            return;
        }

        if (dwell is not null)
        {
            if (!WaitMotionDone(generation)) return;
            int ms = TimeScale <= 0 ? 0 : (int)(dwell.Value * 1000 / TimeScale);
            if (ms > 0) Thread.Sleep(ms);
            Send("ok");
            return;
        }

        if (probeCode is not null)
        {
            RunProbe(words, absolute, machineCoords, probeCode.Value, generation);
            return;
        }

        bool hasAxis = words.Any(w => w.Letter is 'X' or 'Y' or 'Z');
        if (hasAxis)
        {
            if (!WaitPlannerRoom(generation)) return;
            lock (_sync)
            {
                if (_generation != generation) return;
                if (motion >= 0) _motionMode = motion;
                var target = Target(words, absolute, machineCoords);
                var from = PlannedEnd();
                bool zOnly = Math.Abs(target.X - from.X) < 1e-9 && Math.Abs(target.Y - from.Y) < 1e-9;
                double feed = _motionMode == 0 ? (zOnly ? RapidZ : RapidXY) : _feed;
                _jogging = false;
                PlanMove(target.X, target.Y, target.Z, feed);
            }
        }

        Send("ok");
    }

    private void RunProbe(List<Word> words, bool absolute, bool machineCoords, int code, long generation)
    {
        if (!WaitMotionDone(generation)) return;

        (double X, double Y, double Z) start;
        (double X, double Y, double Z) target;
        double feed;
        lock (_sync)
        {
            if (_generation != generation) return;
            start = PositionAt(VirtualNow());
            target = Target(words, absolute, machineCoords);
            feed = _feed;
        }

        if (feed <= 0) { Send("error:22"); return; }

        if (PinTriggeredAt(start))
        {
            lock (_sync) { StopMotionLocked(); _alarm = true; }
            RaiseAlarm(4);
            return;
        }

        // Straight-line probe: find the first point where the input triggers (Z-only moves are the
        // common case; XY travel is sampled).
        double len = Math.Sqrt(Sq(target.X - start.X) + Sq(target.Y - start.Y) + Sq(target.Z - start.Z));
        int steps = Math.Max(1, (int)Math.Ceiling(len / 0.01));
        (double X, double Y, double Z)? contact = null;
        for (int i = 1; i <= steps && contact is null; i++)
        {
            double f = (double)i / steps;
            var p = (start.X + (target.X - start.X) * f, start.Y + (target.Y - start.Y) * f, start.Z + (target.Z - start.Z) * f);
            double? trig = TriggerZ(p.Item1, p.Item2);
            if (trig is not null && p.Item3 <= trig.Value)
            {
                // Exact crossing on the Z axis for a vertical probe.
                double z = Math.Abs(target.X - start.X) < 1e-9 && Math.Abs(target.Y - start.Y) < 1e-9
                    ? trig.Value
                    : p.Item3;
                contact = (p.Item1, p.Item2, z);
            }
        }

        if (contact is null)
        {
            lock (_sync)
            {
                PlanMove(target.X, target.Y, target.Z, feed, checkCrash: false);
            }

            if (!WaitMotionDone(generation)) return;
            lock (_sync) _lastProbe = (target.X, target.Y, target.Z, false);

            // A tool that searched past the surface without contact (off the board, clip loose) was
            // driven into the laminate or the bed: on a real V bit that is a broken tip.
            if (ToolInstalled && target.Z - ToolStickoutMm < Workpiece.SurfaceZ(target.X, target.Y))
            {
                lock (_crashes)
                {
                    _crashes.Add(string.Create(CultureInfo.InvariantCulture,
                        $"fresa {Workpiece.SurfaceZ(target.X, target.Y) - (target.Z - ToolStickoutMm):0.###} mm abaixo da superfície sem contato em X{target.X:0.###} Y{target.Y:0.###}"));
                }
            }

            if (code == 2)
            {
                lock (_sync) _alarm = true;
                RaiseAlarm(5);
                return;
            }

            Send($"[PRB:{Fmt(target.X)},{Fmt(target.Y)},{Fmt(target.Z)}:0]");
            Send("ok");
            return;
        }

        var c = contact.Value;
        double noise = NoiseMm > 0 ? Gaussian() * NoiseMm : 0;
        double reportedZ = c.Z + noise;

        // GRBL stops on the trigger with a deceleration, so the axis overshoots a little.
        double v = feed / 60.0;
        double overshoot = ZAccel > 0 ? v * v / (2 * ZAccel) : 0;
        double finalZ = Math.Max(c.Z - overshoot, target.Z);
        if (ToolInstalled && CopperClipped) MaxToolPressMm = Math.Max(MaxToolPressMm, c.Z - finalZ);

        lock (_sync)
        {
            PlanMove(c.X, c.Y, finalZ, feed, checkCrash: false);
        }

        if (!WaitMotionDone(generation)) return;
        lock (_sync) _lastProbe = (c.X, c.Y, reportedZ, true);
        Send($"[PRB:{Fmt(c.X)},{Fmt(c.Y)},{Fmt(reportedZ)}:1]");
        Send("ok");
    }

    /// <summary>The machine-coordinate target of a block (caller holds _sync).</summary>
    private (double X, double Y, double Z) Target(List<Word> words, bool absolute, bool machineCoords)
    {
        var from = PlannedEnd();
        double? x = Axis(words, 'X'), y = Axis(words, 'Y'), z = Axis(words, 'Z');

        if (machineCoords)
        {
            return (x is null ? from.X : x.Value * _unitScale,
                    y is null ? from.Y : y.Value * _unitScale,
                    z is null ? from.Z : z.Value * _unitScale);
        }

        if (absolute)
        {
            return (x is null ? from.X : x.Value * _unitScale + _wcoX,
                    y is null ? from.Y : y.Value * _unitScale + _wcoY,
                    z is null ? from.Z : z.Value * _unitScale + _wcoZ);
        }

        return (from.X + (x ?? 0) * _unitScale, from.Y + (y ?? 0) * _unitScale, from.Z + (z ?? 0) * _unitScale);
    }

    // ---------------------------------------------------------------- helpers

    private readonly record struct Word(char Letter, double Value);

    private static List<Word> Words(string line)
    {
        var words = new List<Word>();
        int i = 0;
        while (i < line.Length)
        {
            char letter = line[i];
            if (!char.IsLetter(letter)) { i++; continue; }
            int j = i + 1;
            while (j < line.Length && (char.IsDigit(line[j]) || line[j] is '.' or '-' or '+')) j++;
            if (j > i + 1 && double.TryParse(line.AsSpan(i + 1, j - i - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            {
                words.Add(new Word(letter, value));
            }

            i = j;
        }

        return words;
    }

    private static double? Axis(List<Word> words, char axis)
    {
        foreach (var w in words) if (w.Letter == axis) return w.Value;
        return null;
    }

    private static string StripComments(string line)
    {
        var sb = new StringBuilder(line.Length);
        int depth = 0;
        foreach (char ch in line)
        {
            if (ch == ';' && depth == 0) break;
            if (ch == '(') { depth++; continue; }
            if (ch == ')') { if (depth > 0) depth--; continue; }
            if (depth == 0) sb.Append(ch);
        }

        return sb.ToString();
    }

    private static bool Is(double value, double code) => Math.Abs(value - code) < 1e-6;

    private static double Sq(double v) => v * v;

    private double Gaussian()
    {
        double u1 = 1.0 - _random.NextDouble(), u2 = _random.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Sin(2.0 * Math.PI * u2);
    }

    private static string Fmt(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    public void Dispose()
    {
        _running = false;
        try { _listener.Stop(); } catch { /* shutting down */ }
        try { _client?.Close(); } catch { /* shutting down */ }
        _acceptThread.Join(TimeSpan.FromSeconds(2));
        _worker.Join(TimeSpan.FromSeconds(2));
        _lines.Dispose();
    }

    private static class GrblProtocolText
    {
        public const string AlarmLock = "[MSG:'$H'|'$X' to unlock]";
    }
}
