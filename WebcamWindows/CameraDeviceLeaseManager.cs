using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace WebcamWindows
{
    internal sealed class CameraDeviceLeaseManager
    {
        private readonly ConcurrentDictionary<string, SemaphoreSlim> gates =
            new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);

        public async ValueTask<IDisposable> AcquireAsync(string deviceId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
                throw new ArgumentException("A camera device identifier is required.", nameof(deviceId));

            SemaphoreSlim gate = gates.GetOrAdd(deviceId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new Lease(gate);
        }

        private sealed class Lease : IDisposable
        {
            private SemaphoreSlim gate;

            public Lease(SemaphoreSlim gate)
            {
                this.gate = gate;
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref gate, null)?.Release();
            }
        }
    }
}
