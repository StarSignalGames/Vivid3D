# Generate Virtual3D.mx from the HTML docs tree.
$ErrorActionPreference = "Stop"
$DocsRoot = "C:\GameProjects\Docs"
$Project = "C:\GameProjects\Virtual3D\Tools\DocsToMx\DocsToMx.csproj"
$Out = Join-Path $DocsRoot "Virtual3D.mx"

dotnet run --project $Project -c Debug -p:Platform=x64 -- $DocsRoot $Out
