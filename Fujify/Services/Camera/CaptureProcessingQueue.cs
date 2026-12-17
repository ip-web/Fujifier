/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Fujify.Services.Camera
{
    /// <summary>
    /// Deferred non-blocking capture queue so consecutive camera shutter presses return immediately
    /// while LUT baking, UltraHDR gainmap encoding, RAW burst stacking, and gallery registration run in the background.
    /// </summary>
    public sealed class CaptureProcessingQueue : IDisposable
    {
        private readonly Channel<Func<Task>> _channel;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _workerTask;
        private int _pendingCount;

        public event Action<int>? PendingCountChanged;

        public int PendingCount => Volatile.Read(ref _pendingCount);

        public CaptureProcessingQueue()
        {
            _channel = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
            _workerTask = Task.Run(ProcessLoopAsync);
        }

        public void Enqueue(Func<Task> job)
        {
            if (job == null || _cts.IsCancellationRequested) return;
            int count = Interlocked.Increment(ref _pendingCount);
            PendingCountChanged?.Invoke(count);
            if (!_channel.Writer.TryWrite(job))
            {
                int after = Interlocked.Decrement(ref _pendingCount);
                PendingCountChanged?.Invoke(after);
            }
        }

        private async Task ProcessLoopAsync()
        {
            try
            {
                await foreach (var job in _channel.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
                {
                    try
                    {
                        await job().ConfigureAwait(false);
                    }
                    catch
                    {
                        // Individual capture jobs report their own status errors
                    }
                    finally
                    {
                        int after = Interlocked.Decrement(ref _pendingCount);
                        PendingCountChanged?.Invoke(after);
                    }
                }
            }
            catch (OperationCanceledException) { }
        }

        public void Dispose()
        {
            _channel.Writer.TryComplete();
            _cts.Cancel();
            _cts.Dispose();
        }

        /// <summary>
        /// Stops accepting new jobs and completes once every job already in the queue has run.
        /// Unlike <see cref="Dispose"/> this lets the queued captures finish instead of dropping
        /// them, so callers can drain before disposing the camera service they depend on.
        /// </summary>
        public Task DrainAsync()
        {
            _channel.Writer.TryComplete();
            return _workerTask;
        }
    }
}
