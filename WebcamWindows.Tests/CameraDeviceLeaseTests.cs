using System;
using System.Threading;
using System.Threading.Tasks;
using WebcamWindows;
using Xunit;

namespace WebcamWindows.Tests
{
    public class CameraDeviceLeaseTests
    {
        [Fact]
        public async Task SameDeviceCannotBeLeasedTwiceUntilReleased()
        {
            var manager = new CameraDeviceLeaseManager();
            IDisposable first = await manager.AcquireAsync("camera-one");

            try
            {
                ValueTask<IDisposable> pending = manager.AcquireAsync("CAMERA-ONE");
                Assert.False(pending.IsCompleted);
                first.Dispose();

                using IDisposable second = await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally
            {
                first.Dispose();
            }
        }

        [Fact]
        public async Task DifferentDevicesCanBeLeasedConcurrently()
        {
            var manager = new CameraDeviceLeaseManager();

            using IDisposable first = await manager.AcquireAsync("camera-one");
            using IDisposable second = await manager.AcquireAsync("camera-two").AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }

        [Fact]
        public async Task WaitingLeaseCanBeCancelledWithoutReleasingTheCurrentOwner()
        {
            var manager = new CameraDeviceLeaseManager();
            using IDisposable first = await manager.AcquireAsync("camera-one");
            using var cancellation = new CancellationTokenSource();

            Task<IDisposable> waiting = manager.AcquireAsync("camera-one", cancellation.Token).AsTask();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }

        [Fact]
        public async Task LeaseRequiresAStableDeviceIdentifier()
        {
            var manager = new CameraDeviceLeaseManager();

            await Assert.ThrowsAsync<ArgumentException>(() => manager.AcquireAsync(" ").AsTask());
        }
    }
}
