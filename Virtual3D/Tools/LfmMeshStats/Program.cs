using Virtual3D.Draw;

string path = args.Length > 0
    ? args[0]
    : @"C:\GameProjects\NegativePlus\merged\merged005.lfm";

var model = NativeModelCache.Load(path, null);
if (model == null)
{
    Console.WriteLine("LOAD FAILED: " + path);
    return 1;
}

long sumV = 0, sumI = 0;
Console.WriteLine($"meshes={model.Meshes.Count}");
for (int i = 0; i < model.Meshes.Count; i++)
{
    var mesh = model.Meshes[i];
    int v = mesh.Vertices?.Length ?? 0;
    int ix = mesh.Indices?.Length ?? 0;
    sumV += v;
    sumI += ix;
    var aabb = mesh.LocalAABB;
    Console.WriteLine(
        $"mesh[{i}] id={mesh.MeshId} v={v:N0} i={ix:N0} tris={ix / 3:N0} " +
        $"aabb=({aabb.Min.X:F1},{aabb.Min.Y:F1},{aabb.Min.Z:F1})-({aabb.Max.X:F1},{aabb.Max.Y:F1},{aabb.Max.Z:F1})");
}
Console.WriteLine($"TOTAL verts={sumV:N0} indices={sumI:N0} tris={sumI / 3:N0}");
const int maxV = 10_000_000;
const int maxI = 30_000_000; // guess; print actual from comment if wrong
Console.WriteLine($"overVertCap10M={sumV > maxV} overIndexCap30M={sumI > maxI}");
return 0;
