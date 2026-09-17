using DocsToMx;

if (args.Length > 0 &&
    (string.Equals(args[0], "--specs", StringComparison.OrdinalIgnoreCase) ||
     string.Equals(args[0], "specs", StringComparison.OrdinalIgnoreCase)))
{
    string specsOut = args.Length > 1
        ? args[1]
        : Path.Combine(@"C:\GameProjects\Docs", "SystemRequirements.mx");

    Console.WriteLine($"[DocsToMx] Building system-requirements MX -> '{specsOut}'");
    using var specs = SpecsMxBuilder.Build();
    specs.Save(specsOut);
    Console.WriteLine(
        $"[DocsToMx] Wrote {specsOut} ({new FileInfo(specsOut).Length} bytes, {specs.Pages.Count} pages, {specs.Index.Count} index entries)");
    return 0;
}

string docsRoot = args.Length > 0 ? args[0] : @"C:\GameProjects\Docs";
string output = args.Length > 1 ? args[1] : Path.Combine(docsRoot, "Virtual3D.mx");

if (!Directory.Exists(docsRoot))
{
    Console.Error.WriteLine($"Docs folder not found: {docsRoot}");
    return 1;
}

Console.WriteLine($"[DocsToMx] Converting '{docsRoot}' -> '{output}'");
using var mx = HtmlDocsConverter.Convert(docsRoot);
mx.Save(output);
Console.WriteLine($"[DocsToMx] Wrote {output} ({new FileInfo(output).Length} bytes, {mx.Pages.Count} pages, {mx.Media.Count} images)");
return 0;
