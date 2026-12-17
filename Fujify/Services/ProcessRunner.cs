/*
 * This file is part of Fujify.
 *
 * Copyright (C) 2024 Isidore Paulin contact@ipweb.dev
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Fujify.Services
{
    public class ProcessRunner : IProcessRunner
    {
        /// <summary>Default upper bound for a synchronous child process (five minutes).</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

        private readonly TimeSpan _timeout;

        public ProcessRunner() : this(DefaultTimeout)
        {
        }

        public ProcessRunner(TimeSpan timeout)
        {
            if (timeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(timeout), "The process timeout must be finite and positive.");
            }

            _timeout = timeout;
        }

        /// <summary>Upper bound applied by the synchronous Run overloads.</summary>
        public TimeSpan Timeout => _timeout;

        public (int ExitCode, string Output, string Error) Run(string fileName, string arguments)
            => RunCore(CreateStartInfo(fileName, arguments, null));

        public (int ExitCode, string Output, string Error) Run(string fileName, IReadOnlyList<string> arguments)
            => RunCore(CreateStartInfo(fileName, null, arguments));

        public Task<(int ExitCode, string Output, string Error)> RunAsync(string fileName, string arguments, CancellationToken cancellationToken = default)
            => RunAsyncCore(CreateStartInfo(fileName, arguments, null), cancellationToken);

        public Task<(int ExitCode, string Output, string Error)> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
            => RunAsyncCore(CreateStartInfo(fileName, null, arguments), cancellationToken);

        private static ProcessStartInfo CreateStartInfo(string fileName, string? arguments, IReadOnlyList<string>? argumentList)
        {
            var processInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            if (argumentList != null)
            {
                foreach (string argument in argumentList)
                {
                    processInfo.ArgumentList.Add(argument);
                }
            }
            else
            {
                processInfo.Arguments = arguments ?? string.Empty;
            }

            return processInfo;
        }

        private (int ExitCode, string Output, string Error) RunCore(ProcessStartInfo processInfo)
        {
            try
            {
                using var process = Process.Start(processInfo);
                if (process == null)
                {
                    return (-1, string.Empty, "Failed to start process.");
                }

                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();

                int timeoutMilliseconds = (int)Math.Min(int.MaxValue, Math.Ceiling(_timeout.TotalMilliseconds));
                if (!process.WaitForExit(timeoutMilliseconds))
                {
                    TryKillProcessTree(process);
                    try { process.WaitForExit(5000); } catch { }

                    // Give the redirected readers a bounded chance to drain the killed tree's pipes.
                    try
                    {
                        Task.WaitAll(new Task[] { outputTask, errorTask }, TimeSpan.FromSeconds(2));
                    }
                    catch
                    {
                        // The timeout result below is the useful error even if a reader was aborted.
                    }

                    string timeoutError = $"Process timed out after {_timeout.TotalSeconds:0.###} s and was terminated.";
                    return (-1, TryGetOutput(outputTask), timeoutError);
                }

                Task.WaitAll(outputTask, errorTask);

                return (process.ExitCode, outputTask.Result, errorTask.Result);
            }
            catch (Exception ex)
            {
                return (-1, string.Empty, ex.Message);
            }
        }

        private static string TryGetOutput(Task<string> outputTask)
        {
            try
            {
                return outputTask.IsCompleted ? outputTask.Result : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void TryKillProcessTree(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore the race with a process that exits while we are killing it.
            }
        }

        private static async Task<(int ExitCode, string Output, string Error)> RunAsyncCore(ProcessStartInfo processInfo, CancellationToken cancellationToken)
        {
            try
            {
                using var process = Process.Start(processInfo);
                if (process == null)
                {
                    return (-1, string.Empty, "Failed to start process.");
                }

                using var reg = cancellationToken.Register(() =>
                {
                    TryKillProcessTree(process);
                });

                var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

                await Task.WhenAll(outputTask, errorTask);
                await process.WaitForExitAsync(cancellationToken);

                return (process.ExitCode, await outputTask, await errorTask);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (-1, string.Empty, ex.Message);
            }
        }
    }
}
