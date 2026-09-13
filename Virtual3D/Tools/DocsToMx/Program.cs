using DocsToMx;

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
