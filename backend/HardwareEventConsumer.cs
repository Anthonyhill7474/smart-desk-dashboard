using SmartDeskDashboard.Api.Hardware;

internal sealed class HardwareEventConsumer(
    IHardwareProvider provider, DashboardState state, DashboardUpdates updates, ILogger<HardwareEventConsumer> logger)
    : BackgroundService, IAsyncDisposable
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim providerAccess = new(1, 1);
    private readonly Lock shutdownLock = new();
    private volatile CancellationTokenSource? connection;
    private Task? shutdown;

    public bool IsAvailable => connection is { IsCancellationRequested: false } && provider.IsAvailable;

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (provider is UnavailableHardwareProvider)
                return;

            while (!stoppingToken.IsCancellationRequested)
            {
                if (connection is { } current)
                {
                    try
                    {
                        using var read = CancellationTokenSource.CreateLinkedTokenSource(current.Token, stoppingToken);
                        if (IsAvailable)
                            await PublishAvailabilityAsync(true, read.Token);

                        await ReadEventsAsync(read.Token);
                    }
                    catch (OperationCanceledException) when (current.IsCancellationRequested || stoppingToken.IsCancellationRequested)
                    {
                        // A failed write interrupts the reader so the same worker can reconnect.
                    }
                    finally
                    {
                        await CloseConnectionAsync(current);
                    }

                    await PublishAvailabilityAsync(false, stoppingToken);
                }

                await Task.Delay(RetryDelay, stoppingToken);
                await InitializeAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown can interrupt either a read or a retry.
        }
    }

    public async ValueTask<bool> TrySetLedAsync(LedCommand command, CancellationToken cancellationToken)
    {
        await providerAccess.WaitAsync(cancellationToken);
        try
        {
            if (connection is not { IsCancellationRequested: false } current || !provider.IsAvailable)
                return false;

            using var write = CancellationTokenSource.CreateLinkedTokenSource(current.Token, cancellationToken);
            await provider.SetLedAsync(command, write.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (connection is not { IsCancellationRequested: false })
        {
            return false;
        }
        catch (InvalidOperationException) when (!provider.IsAvailable)
        {
            // The provider can report a normal disconnect between the availability check and the write.
            return false;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Hardware LED write failed. The provider will reconnect.");
            if (connection is { } current)
                await current.CancelAsync();
            return false;
        }
        finally
        {
            providerAccess.Release();
        }
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await provider.InitializeAsync(cancellationToken);
            connection = new CancellationTokenSource();
        }
        catch (Exception exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(exception, "Hardware initialization failed. Retrying in {RetryDelay}.", RetryDelay);
        }
    }

    private async Task ReadEventsAsync(CancellationToken cancellationToken)
    {
        var readingProvider = true;
        try
        {
            await foreach (var hardwareEvent in provider.ReadEventsAsync(cancellationToken).WithCancellation(cancellationToken))
            {
                readingProvider = false;
                cancellationToken.ThrowIfCancellationRequested();
                if (hardwareEvent is HardwareAvailabilityChanged availability)
                    await PublishAvailabilityAsync(availability.IsAvailable, cancellationToken);
                else
                    await PublishEventAsync(hardwareEvent, cancellationToken);
                readingProvider = true;
            }

            if (!cancellationToken.IsCancellationRequested)
                logger.LogWarning("Hardware event stream ended. The provider will reconnect.");
        }
        catch (Exception exception) when (readingProvider)
        {
            if (!cancellationToken.IsCancellationRequested)
                logger.LogWarning(exception, "Hardware event stream failed. The provider will reconnect.");
        }
    }

    private async Task PublishAvailabilityAsync(bool available, CancellationToken cancellationToken)
    {
        if (state.GetSnapshot().IsHardwareAvailable != available)
            await PublishEventAsync(new HardwareAvailabilityChanged(available), cancellationToken);
    }

    private async Task PublishEventAsync(HardwareEvent hardwareEvent, CancellationToken cancellationToken)
    {
        var (snapshot, changed) = state.Dispatch(hardwareEvent);
        if (changed)
            await updates.PublishStateAsync(snapshot, cancellationToken);
        await updates.PublishHardwareEventAsync(hardwareEvent, snapshot, cancellationToken);
    }

    private async Task CloseConnectionAsync(CancellationTokenSource current)
    {
        await current.CancelAsync();
        await providerAccess.WaitAsync();
        try
        {
            connection = null;
            current.Dispose();
        }
        finally
        {
            providerAccess.Release();
        }
    }

    public override Task StopAsync(CancellationToken cancellationToken) =>
        ShutdownAsync().WaitAsync(cancellationToken);

    public ValueTask DisposeAsync() => new(ShutdownAsync());

    private Task ShutdownAsync()
    {
        lock (shutdownLock)
            return shutdown ??= ShutdownCoreAsync();
    }

    private async Task ShutdownCoreAsync()
    {
        base.Dispose();
        if (ExecuteTask is { } worker)
            await worker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (connection is { } current)
            await CloseConnectionAsync(current);

        try
        {
            await provider.DisposeAsync();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Hardware provider disposal failed.");
        }
    }
}
