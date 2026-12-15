using System.Windows;
using System.Windows.Threading;

namespace Pulsar.App.Services;

/// <summary>
/// Junta uma rajada de eventos vindos da thread serial num único refresh na thread de UI.
/// </summary>
/// <remarks>
/// Durante o stream a <see cref="coppercli.Core.Controllers.Machine"/> ergue um evento por "ok"
/// (centenas por segundo em isolamento, com segmentos curtos) além dos status reports. Cada
/// assinante postava um <c>BeginInvoke</c> por evento, em prioridade Normal — acima de Input e
/// Render —, e a fila do dispatcher crescia mais rápido do que esvaziava: o app ficava lento e o
/// Windows o marcava como "Não respondendo". Aqui fica no máximo UM refresh pendente; ele lê o
/// estado mais recente quando roda, então nada se perde, e roda em Background, abaixo da entrada
/// do usuário e da renderização.
/// </remarks>
public sealed class UiCoalescer
{
    private readonly Action _refresh;
    private readonly Action<Action> _post;
    private int _pending;

    public UiCoalescer(Action refresh)
        : this(refresh, PostToDispatcher)
    {
    }

    /// <summary>Para testes: <paramref name="post"/> decide onde e quando o refresh roda.</summary>
    public UiCoalescer(Action refresh, Action<Action> post)
    {
        _refresh = refresh;
        _post = post;
    }

    /// <summary>Pede um refresh. Seguro de qualquer thread; chamadas enquanto um está pendente são absorvidas.</summary>
    public void Request()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1) return;
        _post(Run);
    }

    private void Run()
    {
        // Liberar antes de rodar: um evento que chega durante o refresh agenda o próximo, para o
        // último estado (fim do job, alarme) nunca ficar sem ser mostrado.
        Interlocked.Exchange(ref _pending, 0);
        _refresh();
    }

    private static void PostToDispatcher(Action run)
    {
        // Sem app (headless) não há UI a atualizar; nunca rodar o refresh na thread serial.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(run, DispatcherPriority.Background);
    }
}
