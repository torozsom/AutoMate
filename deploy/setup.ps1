<# Prepare the local Compose files and Web user secrets with the repository's .NET SDK. #>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath (Join-Path $PSScriptRoot '..')
try
{
    & dotnet run --file deploy/development/LocalSetup.cs
    if ($LASTEXITCODE -ne 0)
    {
        exit $LASTEXITCODE
    }
}
finally
{
    Pop-Location
}
