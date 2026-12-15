using Pulsar.App.Services;
using Xunit;

namespace Pulsar.App.Tests;

public class UiCoalescerTests
{
    [Fact]
    public void A_burst_of_requests_posts_a_single_refresh()
    {
        var posted = new List<Action>();
        int refreshes = 0;
        var coalescer = new UiCoalescer(() => refreshes++, posted.Add);

        for (int i = 0; i < 500; i++) coalescer.Request();

        Assert.Single(posted);
        posted[0]();
        Assert.Equal(1, refreshes);
    }

    [Fact]
    public void A_request_during_or_after_the_refresh_schedules_another()
    {
        var posted = new Queue<Action>();
        int refreshes = 0;
        UiCoalescer? coalescer = null;
        coalescer = new UiCoalescer(() =>
        {
            refreshes++;
            // O fim do job chega enquanto o refresh anterior roda: não pode ser perdido.
            if (refreshes == 1) coalescer!.Request();
        }, posted.Enqueue);

        coalescer.Request();
        posted.Dequeue()();
        Assert.Single(posted);
        posted.Dequeue()();
        Assert.Equal(2, refreshes);

        coalescer.Request();
        Assert.Single(posted);
    }

    [Fact]
    public async Task Requests_from_many_threads_post_at_most_one_pending_refresh()
    {
        int posts = 0;
        var coalescer = new UiCoalescer(() => { }, _ => Interlocked.Increment(ref posts));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 10_000; i++) coalescer.Request();
        })));

        Assert.Equal(1, posts);
    }
}
