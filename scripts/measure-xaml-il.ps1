# Lists the largest IL method bodies in a compiled Fujifier assembly, so the
# XAML populate methods can be measured before they get too big.
#
# Why this exists: the generated !XamlIlPopulate for a XAML file grows with
# the markup in it, and on arm64 ReadyToRun a method that grows past ~1 MB
# once compiled mis-loads its read-only constants (dotnet/runtime#137346; see
# Fujify.Android/AGENTS.md). Measured sizes after the editor split:
#   PhotoEditorView 132 KB, PhotoEditorInspectorPanel 216 KB, MainView 223 KB
# The script warns when a populate method reaches -WarnAtBytes (300 KB).
#
# Measure the ILLink-trimmed Android Release assembly, which is what crossgen
# sees. The default locates the newest linked Fujifier.dll under
# Fujify.Android/obj/Release; build the app first:
#   dotnet build Fujify.Android/Fujify.Android.csproj -c Release -r android-arm64
#   pwsh scripts/measure-xaml-il.ps1
#   pwsh scripts/measure-xaml-il.ps1 -AssemblyPath <Fujifier.dll> -Threshold 200000

param(
    [string]$AssemblyPath = "",
    [int]$Threshold = 32768,
    [int]$WarnAtBytes = 300000,
    [int]$Top = 20
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if (-not $AssemblyPath) {
    $linked = Get-ChildItem (Join-Path $root "Fujify.Android/obj") -Recurse -File -Filter "Fujifier.dll" -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -eq "linked" -and $_.FullName -match "\\Release\\" } |
        Sort-Object LastWriteTime -Descending
    if (-not $linked) {
        throw "No linked Fujifier.dll found under Fujify.Android/obj/Release. Build the Android app in Release first, or pass -AssemblyPath."
    }
    $AssemblyPath = $linked[0].FullName
}
if (-not (Test-Path -LiteralPath $AssemblyPath)) { throw "Assembly not found: $AssemblyPath" }

if (-not ("FujifyXamlIlProbe" -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

public sealed class FujifyIlMethodSize
{
    public string Type { get; set; }
    public string Method { get; set; }
    public int Size { get; set; }
}

public static class FujifyXamlIlProbe
{
    // Every method body in the assembly, with its IL byte length. Read-only:
    // this only decodes metadata and never loads or runs the assembly.
    public static FujifyIlMethodSize[] Read(string path)
    {
        using (FileStream stream = File.OpenRead(path))
        using (PEReader pe = new PEReader(stream))
        {
            MetadataReader md = pe.GetMetadataReader();
            List<FujifyIlMethodSize> rows = new List<FujifyIlMethodSize>();
            foreach (MethodDefinitionHandle handle in md.MethodDefinitions)
            {
                MethodDefinition method = md.GetMethodDefinition(handle);
                if (method.RelativeVirtualAddress == 0) continue;

                int size;
                try { size = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes().Length; }
                catch (BadImageFormatException) { continue; }

                string typeName = "";
                TypeDefinitionHandle typeHandle = method.GetDeclaringType();
                if (!typeHandle.IsNil)
                {
                    TypeDefinition type = md.GetTypeDefinition(typeHandle);
                    typeName = md.GetString(type.Namespace) + "." + md.GetString(type.Name);
                }

                rows.Add(new FujifyIlMethodSize { Type = typeName, Method = md.GetString(method.Name), Size = size });
            }
            return rows.ToArray();
        }
    }
}
'@
}

$rows = @([FujifyXamlIlProbe]::Read($AssemblyPath))
$populate = @($rows | Where-Object { $_.Method -eq "!XamlIlPopulate" } | Sort-Object Size -Descending)

Write-Host ""
Write-Host ("Assembly: {0}  ({1:N0} methods)" -f $AssemblyPath, $rows.Count)
Write-Host ""
Write-Host ("Largest IL methods (>={0:N0} bytes, top {1}):" -f $Threshold, $Top)
$rows | Sort-Object Size -Descending | Where-Object { $_.Size -ge $Threshold } | Select-Object -First $Top | ForEach-Object {
    Write-Host ("  {0,10:N0}  {1}::{2}" -f $_.Size, $_.Type, $_.Method)
}
Write-Host ""
Write-Host "XAML populate methods (!XamlIlPopulate):"
foreach ($row in $populate) {
    Write-Host ("  {0,10:N0}  {1}" -f $row.Size, $row.Type)
}

$over = @($populate | Where-Object { $_.Size -ge $WarnAtBytes })
if ($over.Count -gt 0) {
    Write-Warning ("{0} XamlIlPopulate method(s) are >= {1:N0} bytes of IL. On arm64 ReadyToRun a method this size is at risk of dotnet/runtime#137346; split the XAML into a child UserControl (see Fujify.Android/AGENTS.md)." -f $over.Count, $WarnAtBytes)
}