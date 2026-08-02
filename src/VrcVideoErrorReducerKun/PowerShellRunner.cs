using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace VrcVideoErrorReducerKun
{
    public sealed class PowerShellResult
    {
        public int ExitCode { get; set; }
        public string StandardOutput { get; set; }
        public string StandardError { get; set; }
    }

    public static class PowerShellRunner
    {
        public static async Task<PowerShellResult> RunAsync(string script)
        {
            string encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            // This app runs elevated and may sit in a user-writable folder
            // (e.g. Downloads). A bare "powershell.exe" is resolved against the
            // application directory first, so a planted binary there would run
            // with admin rights. Always use the System32 copy.
            string powerShellPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = powerShellPath,
                Arguments = "-NoProfile -NonInteractive -EncodedCommand " + encodedCommand,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var process = Process.Start(startInfo))
            {
                Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                Task<string> errorTask = process.StandardError.ReadToEndAsync();

                await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false);
                process.WaitForExit();

                return new PowerShellResult
                {
                    ExitCode = process.ExitCode,
                    StandardOutput = outputTask.Result,
                    StandardError = errorTask.Result
                };
            }
        }
    }
}
