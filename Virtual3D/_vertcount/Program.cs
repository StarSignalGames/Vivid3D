using System;
using System.Linq;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.Draw;
using Virtual3D.World;

class P {
  static float Ang(Quaternion a, Quaternion b) {
    float d = MathF.Min(1f, MathF.Abs(a.X*b.X+a.Y*b.Y+a.Z*b.Z+a.W*b.W));
    return MathHelper.RadiansToDegrees(2f*MathF.Acos(d));
  }
  static void Main() {
    ProjectInfo.CurrentProjectPath = @"C:\GameProjects\SpyGame";
    var m = ResourceManager.LoadModel("content/mesh/fps/pistol/fpsPistol.fbx")!;
    var proto = ResourceManager.GetSharedModel("content/mesh/fps/pistol/fpsPistol.fbx")!;
    var clip = proto.Animations.First(a => a.Name.Contains("Idle"));
    // ExtractAssimp bind via LoadSceneBindPoses
    var fileBind = ModelImporter.LoadSceneBindPoses(@"C:\GameProjects\SpyGame\content\mesh\fps\pistol\fpsPistol.fbx");
    Console.WriteLine($"fileBind={fileBind.Count} rest={proto.RestBindPoses.Count}");
    foreach (var name in new[]{"hand.R","weapon","upper_arm.R","forearm.R","shoulder.R","hips","torso"}) {
      string key = ModelImporter.NormalizeBoneName(name);
      bool hasR = proto.RestBindPoses.TryGetValue(key, out var r);
      bool hasF = fileBind.TryGetValue(key, out var f);
      bool hasC = clip.Channels.Keys.Any(k => ModelImporter.NormalizeBoneName(k)==key);
      if (!hasR && !hasF) { Console.WriteLine($"{name}: missing"); continue; }
      float rf = (hasR && hasF) ? Ang(r.Rotation, f.Rotation) : -1;
      float rk = -1;
      if (hasR && hasC) {
        var ch = clip.Channels.First(kv => ModelImporter.NormalizeBoneName(kv.Key)==key).Value;
        if (ch.RotationKeys.Count>0) rk = Ang(r.Rotation, ch.RotationKeys[0].Value);
      }
      Console.WriteLine($"{name}: restVsFileBind={rf:F2} restVsKey0={rk:F2} posRest={(hasR?r.Position.ToString():"-")} posFile={(hasF?f.Position.ToString():"-")}");
    }
  }
}
