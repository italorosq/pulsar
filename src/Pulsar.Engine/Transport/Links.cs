using System.IO.Ports;
using System.Net.Sockets;

namespace Pulsar.Engine.Transport;

public enum LinkKind
{
    Serial,
    Tcp,
}

/// <summary>Para onde o motor conecta: uma porta serial (a TTC450) ou TCP (o simulador).</summary>
public sealed record LinkSettings
{
    public LinkKind Kind { get; init; }

    public string PortName { get; init; } = "";

    public int BaudRate { get; init; } = 115200;

    /// <summary>
    /// DTR ligado reinicia muitas placas na abertura. Desligado por padrão; no CH340 da TTC450 a placa
    /// reinicia de qualquer forma.
    /// </summary>
    public bool Dtr { get; init; }

    public string Host { get; init; } = "127.0.0.1";

    public int TcpPort { get; init; }

    public static LinkSettings Serial(string portName, int baudRate = 115200, bool dtr = false) =>
        new() { Kind = LinkKind.Serial, PortName = portName, BaudRate = baudRate, Dtr = dtr };

    public static LinkSettings Tcp(string host, int port) =>
        new() { Kind = LinkKind.Tcp, Host = host, TcpPort = port };

    /// <summary>"a porta COM7" ou "127.0.0.1:23", para mensagens.</summary>
    public string Describe() => Kind == LinkKind.Serial ? $"a porta {PortName}" : $"{Host}:{TcpPort}";

    internal ILink CreateLink() => Kind == LinkKind.Serial ? new SerialLink(this) : new TcpLink(this);
}

/// <summary>
/// O enlace de bytes com a controladora. A leitura é síncrona e com tempo limite curto: o motor a
/// chama numa thread própria em laço.
/// </summary>
public interface ILink : IDisposable
{
    void Open();

    bool IsOpen { get; }

    /// <summary>
    /// Espera até o tempo limite do enlace. Devolve 0 se nada chegou e o número de bytes lidos se algo
    /// chegou. Lança <see cref="IOException"/> quando o enlace caiu.
    /// </summary>
    int Read(byte[] buffer);

    void Write(ReadOnlySpan<byte> data);

    void Close();
}

/// <summary>
/// Serial com leitura síncrona e <c>ReadTimeout</c> finito. Leituras assíncronas não são usadas: o driver
/// CH340 3.9.2024.9 responde uma leitura assíncrona pendente com 0 bytes e o .NET a traduz em
/// "operação abortada", derrubando a sessão.
/// </summary>
internal sealed class SerialLink : ILink
{
    private const int ReadTimeoutMs = 100;
    private const int WriteTimeoutMs = 2000;

    /// <summary>Abortos seguidos tolerados antes de considerar a porta perdida.</summary>
    private const int TransientAbortLimit = 5;

    private readonly LinkSettings _settings;
    private SerialPort? _port;
    private int _aborts;

    public SerialLink(LinkSettings settings) => _settings = settings;

    public bool IsOpen => _port?.IsOpen == true;

    public void Open()
    {
        var port = new SerialPort(_settings.PortName, _settings.BaudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            ReadTimeout = ReadTimeoutMs,
            WriteTimeout = WriteTimeoutMs,
            DtrEnable = _settings.Dtr,
            RtsEnable = false,
            ReadBufferSize = 64 * 1024,
            WriteBufferSize = 16 * 1024,
        };

        port.Open();
        port.DiscardInBuffer();
        _port = port;
        _aborts = 0;
    }

    public int Read(byte[] buffer)
    {
        var port = _port ?? throw new IOException("Porta fechada.");
        try
        {
            int read = port.Read(buffer, 0, buffer.Length);
            _aborts = 0;
            return read;
        }
        catch (TimeoutException)
        {
            _aborts = 0;
            return 0;
        }
        catch (IOException) when (port.IsOpen && ++_aborts <= TransientAbortLimit)
        {
            // Um aborto isolado com a porta aberta é o driver, não o cabo.
            return 0;
        }
        catch (InvalidOperationException ex)
        {
            throw new IOException("Porta fechada.", ex);
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        var port = _port ?? throw new IOException("Porta fechada.");
        try
        {
            port.BaseStream.Write(data);
        }
        catch (InvalidOperationException ex)
        {
            throw new IOException("Porta fechada.", ex);
        }
        catch (TimeoutException ex)
        {
            throw new IOException("A porta não aceitou a escrita a tempo.", ex);
        }
    }

    public void Close()
    {
        var port = _port;
        _port = null;
        if (port is null) return;
        try { port.Close(); } catch (Exception) { /* fechando */ }
        port.Dispose();
    }

    public void Dispose() => Close();
}

/// <summary>TCP (o <c>Pulsar.Sim</c> e controladoras por rede). Espera dados com <c>Poll</c>, sem timeout de socket.</summary>
internal sealed class TcpLink : ILink
{
    private const int PollMicroseconds = 100_000;
    private const int ConnectTimeoutMs = 3000;

    private readonly LinkSettings _settings;
    private Socket? _socket;

    public TcpLink(LinkSettings settings) => _settings = settings;

    public bool IsOpen => _socket?.Connected == true;

    public void Open()
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        var connect = socket.ConnectAsync(_settings.Host, _settings.TcpPort);
        if (!connect.Wait(ConnectTimeoutMs))
        {
            socket.Dispose();
            throw new IOException($"{_settings.Describe()} não respondeu.");
        }

        _socket = socket;
    }

    public int Read(byte[] buffer)
    {
        var socket = _socket ?? throw new IOException("Conexão fechada.");
        try
        {
            if (!socket.Poll(PollMicroseconds, SelectMode.SelectRead)) return 0;
            int read = socket.Receive(buffer);
            if (read == 0) throw new IOException("A outra ponta fechou a conexão.");
            return read;
        }
        catch (SocketException ex)
        {
            throw new IOException("Conexão perdida.", ex);
        }
        catch (ObjectDisposedException ex)
        {
            throw new IOException("Conexão fechada.", ex);
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        var socket = _socket ?? throw new IOException("Conexão fechada.");
        try
        {
            while (!data.IsEmpty)
            {
                int sent = socket.Send(data);
                data = data[sent..];
            }
        }
        catch (SocketException ex)
        {
            throw new IOException("Conexão perdida.", ex);
        }
        catch (ObjectDisposedException ex)
        {
            throw new IOException("Conexão fechada.", ex);
        }
    }

    public void Close()
    {
        var socket = _socket;
        _socket = null;
        if (socket is null) return;
        try { socket.Shutdown(SocketShutdown.Both); } catch (Exception) { /* fechando */ }
        socket.Dispose();
    }

    public void Dispose() => Close();
}
