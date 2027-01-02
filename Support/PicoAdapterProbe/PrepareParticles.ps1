# Run after Prepare.ps1 on a disposable adapter copy in the probe project.
param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference = 'Stop'
$Project = (Resolve-Path $Project).Path
if (!(Test-Path "$Project/Assets/Editor/OBMeshBuild.cs")) { throw 'Expected the isolated OBMeshBuild project' }
if (Get-CimInstance Win32_Process -Filter "name='Unity.exe'" | Where-Object { $_.CommandLine -like "*$Project*" }) {
    throw 'Close the benchmark Editor before preparing the SDK copy'
}
$files = @(Get-ChildItem "$Project/AdapterProbe/SpatialAdapter/Exporter/Editor" -Recurse -Filter BundleToolExportManager.cs)
if ($files.Count -ne 1) { throw 'Expected one bundle tool manager' }
$file = $files[0].FullName
$src = [IO.File]::ReadAllText($file)
if ($src.Contains('void OBParticleStep')) { return }
$hook=@'
            void OBParticleStep(string mode)
            {
                var script = System.Environment.GetEnvironmentVariable("OB_PARTICLE_SCRIPT");
                if (string.IsNullOrEmpty(script)) return;
                var args = $"\"{script}\" {mode} \"{inDir}\" \"{outFile}\" \"{k_bundleToolPlatformDir}\"";
                using var step = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("python", args)
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
                string error = step.StandardError.ReadToEnd();
                step.WaitForExit();
                if (step.ExitCode != 0) throw new System.Exception($"[OBParticle] {mode} {error}");
                Debug.Log($"[OBParticle] {mode} complete");
            }
            OBParticleStep("prepare");
'@
# Only modify ExportSpatialBundle. The tool validation method launches a separate process.
$method = $src.IndexOf('public static bool ExportSpatialBundle(')
if ($method -lt 0) { throw 'Unknown export method' }
$start = $src.IndexOf('bundleProcess.Start();', $method)
$wait = 'bundleProcess.WaitForExit();'
$end = $src.IndexOf($wait, $method)
if ($start -lt 0 -or $end -lt $start) { throw 'Unexpected bundle process code' }
$src = $src.Insert($end + $wait.Length, ' OBParticleStep("compile");')
$src = $src.Insert($start, $hook.TrimStart() + [Environment]::NewLine + '            ')
[IO.File]::WriteAllText($file, $src)
