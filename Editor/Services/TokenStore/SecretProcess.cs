#nullable enable

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// The outcome of one helper process run. The standard error text is not kept; only
    /// whether the helper wrote any.
    /// </summary>
    internal sealed class SecretProcessResult
    {
        internal SecretProcessResult(int exitCode, string standardOutput, bool hasErrorOutput)
        {
            ExitCode = exitCode;
            StandardOutput = standardOutput;
            HasErrorOutput = hasErrorOutput;
        }

        internal int ExitCode { get; }

        /// <summary>
        /// Gets the helper's standard output. It can hold the token: never log it or put it in
        /// an exception.
        /// </summary>
        internal string StandardOutput { get; }

        internal bool HasErrorOutput { get; }

        public override string ToString()
        {
            return "SecretProcessResult(ExitCode=" + ExitCode + ")";
        }
    }

    /// <summary>
    /// Runs an out-of-process keychain helper. A secret goes to the helper on standard input,
    /// never on the command line, because process listings expose the arguments of every
    /// process. Helper output never enters an exception or a log.
    /// </summary>
    internal static class SecretProcess
    {
        internal const int DefaultTimeoutMilliseconds = 10000;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        internal static SecretProcessResult Run(
            string fileName,
            string arguments,
            string? standardInput,
            string operation,
            string backend,
            int timeoutMilliseconds = DefaultTimeoutMilliseconds)
        {
            var startInfo = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8,
            };

            using var process = new Process { StartInfo = startInfo };
            try
            {
                if (!process.Start())
                {
                    throw new TokenStoreException(operation, backend, "the helper process did not start");
                }
            }
            catch (Win32Exception exception)
            {
                throw new TokenStoreException(operation, backend, "the helper process did not start", exception);
            }
            catch (InvalidOperationException exception)
            {
                throw new TokenStoreException(operation, backend, "the helper process did not start", exception);
            }

            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();

            WriteInput(process, standardInput);

            if (!process.WaitForExit(timeoutMilliseconds))
            {
                Kill(process);
                throw new TokenStoreException(operation, backend, "the helper process timed out");
            }

            try
            {
                if (!Task.WaitAll(new Task[] { output, error }, timeoutMilliseconds))
                {
                    throw new TokenStoreException(operation, backend, "the helper process output did not close");
                }
            }
            catch (AggregateException)
            {
                throw new TokenStoreException(operation, backend, "the helper process output could not be read");
            }

            return new SecretProcessResult(process.ExitCode, output.Result, error.Result.Length > 0);
        }

        private static void WriteInput(Process process, string? standardInput)
        {
            byte[]? bytes = null;
            try
            {
                if (standardInput is not null)
                {
                    bytes = Utf8.GetBytes(standardInput);
                    Stream stream = process.StandardInput.BaseStream;
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }

                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The helper exited before it read its input. Its exit code reports the failure.
            }
            finally
            {
                if (bytes is not null)
                {
                    Array.Clear(bytes, 0, bytes.Length);
                }
            }
        }

        private static void Kill(Process process)
        {
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
                // The helper already exited.
            }
            catch (Win32Exception)
            {
                // The helper could not be stopped; nothing else to do.
            }
        }
    }
}
