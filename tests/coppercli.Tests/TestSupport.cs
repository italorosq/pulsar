#nullable enable
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Xunit;

namespace coppercli.Tests
{
    /// <summary>
    /// Helpers the upstream suite used to get from <c>WebServerFixture</c>. Pulsar only vendors
    /// the core, so the web-server fixture is gone and these two helpers live on their own.
    /// </summary>
    internal static class TestSupport
    {
        private const int PollIntervalMs = 10;
        private const int DefaultTimeoutMs = 10000;

        /// <summary>Returns once the condition holds; fails with <paramref name="what"/> after the timeout.</summary>
        public static void WaitUntil(Func<bool> until, string what, int timeoutMs = DefaultTimeoutMs)
        {
            // Stopwatch is monotonic: a step in the wall clock during this wait would end it
            // at once or never.
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < timeoutMs)
            {
                if (until()) { return; }
                Thread.Sleep(PollIntervalMs);
            }

            Assert.Fail($"Timed out after {timeoutMs}ms waiting for: {what}");
        }

        /// <summary>A loopback port nothing is listening on.</summary>
        internal static int FreeTcpPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
