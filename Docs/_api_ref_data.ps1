# Auto-generated API reference data. Dot-sourced by _generate_api_ref.ps1
# ASCII-only. Rebuild via _build_api_ref_data.ps1
$ApiTypes = @(
  @{
    Id = 'idynamicproperties'
    TypeName = 'IDynamicProperties'
    Namespace = 'Virtual3D.UI'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Interface for editor property visibility.'
    Members = @(
    @{
      Kind = 'method'
      Name = 'IsPropertyVisible'
      Sig = 'public bool IsPropertyVisible(string propertyName)'
      Summary = 'Interface contract for editor/property visibility.'
      Params = @(
        @{ Name = 'propertyName'; Type = 'string'; Default = $null; Desc = 'Property name used by the inspector filter.' }
      )
    }
    )
  }
  @{
    Id = 'gameobject'
    TypeName = 'GameObject'
    Namespace = 'Virtual3D.World'
    Inherits = 'IDynamicProperties'
    InheritsHref = 'idynamicproperties.html'
    Lead = 'Abstract base for scene and UI objects with 2D transforms, hierarchy, and lifecycle hooks.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Name'
      Sig = 'public string Name { get; set; }'
      Summary = 'Object name (default Object).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Category'
      Sig = 'public string Category { get; set; }'
      Summary = 'Category string (default General).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsActive'
      Sig = 'public bool IsActive { get; set; }'
      Summary = 'Whether object is active and processing updates/rendering.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Tag'
      Sig = 'public object? Tag { get; set; }'
      Summary = 'Arbitrary tag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Position'
      Sig = 'public Vector2 Position { get; set; }'
      Summary = 'Local 2D position.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Rotation'
      Sig = 'public float Rotation { get; set; }'
      Summary = 'Local rotation in degrees.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Direction'
      Sig = 'public float Direction { get; set; }'
      Summary = 'Local direction offset in degrees.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Scale'
      Sig = 'public float Scale { get; set; }'
      Summary = 'Local scale.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Z'
      Sig = 'public float Z { get; set; }'
      Summary = 'Layer depth or height.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Parent'
      Sig = 'public GameObject? Parent { get; set; }'
      Summary = 'Parent; setter rejects hierarchy cycles.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Children'
      Sig = 'public List<GameObject> Children { get; }'
      Summary = 'Child list (mutable).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PhysicsBody'
      Sig = 'public Body? PhysicsBody { get; set; }'
      Summary = '2D Aether physics body.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsExpanded'
      Sig = 'public bool IsExpanded { get; set; }'
      Summary = 'Editor tree expansion.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'WorldRotation'
      Sig = 'public float WorldRotation { get; set; }'
      Summary = 'Parent world rot + local; syncs PhysicsBody on set.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'WorldDirection'
      Sig = 'public float WorldDirection { get; }'
      Summary = 'WorldRotation + Direction.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'WorldScale'
      Sig = 'public float WorldScale { get; set; }'
      Summary = 'Parent scale times local; setter writes local from world.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'WorldPosition'
      Sig = 'public Vector2 WorldPosition { get; set; }'
      Summary = '2D world position via parent transform.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsEditorTransient'
      Sig = 'public bool IsEditorTransient { get; set; }'
      Summary = 'Skips editor rendering when true.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'AddChild'
      Sig = 'public void AddChild(GameObject child, bool preserveWorldTransform = true)'
      Summary = 'Reparents child; optionally preserves 2D world transform.'
      Params = @(
        @{ Name = 'child'; Type = 'GameObject'; Default = $null; Desc = 'Child object to reparent or remove.' }
        @{ Name = 'preserveWorldTransform'; Type = 'bool'; Default = 'true'; Desc = 'When true, keep world transform after reparent.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RemoveChild'
      Sig = 'public void RemoveChild(GameObject child)'
      Summary = 'Unparents; keeps child world transform.'
      Params = @(
        @{ Name = 'child'; Type = 'GameObject'; Default = $null; Desc = 'Child object to reparent or remove.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ClearChildren'
      Sig = 'public void ClearChildren()'
      Summary = 'Removes all children via RemoveChild.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnUpdate'
      Sig = 'public void OnUpdate(FrameEventArgs args)'
      Summary = 'Empty update hook.'
      Params = @(
        @{ Name = 'args'; Type = 'FrameEventArgs'; Default = $null; Desc = 'Frame event arguments from the host loop.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Update'
      Sig = 'public void Update(float dt)'
      Summary = 'Updates children (reverse index loop).'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'OnStop'
      Sig = 'public void OnStop()'
      Summary = 'Empty stop hook.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnDestroy'
      Sig = 'public void OnDestroy()'
      Summary = 'Empty destroy hook.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'SaveState'
      Sig = 'public void SaveState()'
      Summary = 'Saves browsable writable props; recurses children.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'RestoreState'
      Sig = 'public void RestoreState()'
      Summary = 'Restores saved props; recurses children.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'IsPropertyVisible'
      Sig = 'public bool IsPropertyVisible(string propertyName)'
      Summary = 'Always true (IDynamicProperties).'
      Params = @(
        @{ Name = 'propertyName'; Type = 'string'; Default = $null; Desc = 'Property name used by the inspector filter.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SaveConfig'
      Sig = 'public void SaveConfig()'
      Summary = 'Saves config to persistent store; empty default.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'RenderEditor'
      Sig = 'public void RenderEditor(Draw2D renderer, GameCamera camera, Vector2 viewCenter, float iconSize, bool isSelected)'
      Summary = 'Editor render hook; skips if IsEditorTransient.'
      Params = @(
        @{ Name = 'renderer'; Type = 'Draw2D'; Default = $null; Desc = 'Draw2D or game renderer used for the call.' }
        @{ Name = 'camera'; Type = 'GameCamera'; Default = $null; Desc = 'CameraComponent to bind as ActiveCamera.' }
        @{ Name = 'viewCenter'; Type = 'Vector2'; Default = $null; Desc = 'Editor view center in world/UI space.' }
        @{ Name = 'iconSize'; Type = 'float'; Default = $null; Desc = 'Editor icon size in pixels.' }
        @{ Name = 'isSelected'; Type = 'bool'; Default = $null; Desc = 'True when the object is the editor selection.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetUniqueName'
      Sig = 'static string GetUniqueName(string baseName, IEnumerable<string> existingNames)'
      Summary = 'Returns unique name baseName, baseName_1, ...'
      Params = @(
        @{ Name = 'baseName'; Type = 'string'; Default = $null; Desc = 'Preferred name before uniqueness suffixes.' }
        @{ Name = 'existingNames'; Type = 'IEnumerable<string>'; Default = $null; Desc = 'Names already in use.' }
      )
    }
    )
  }
  @{
    Id = 'graphnode'
    TypeName = 'GraphNode'
    Namespace = 'Virtual3D.World'
    Inherits = 'GameObject'
    InheritsHref = 'gameobject.html'
    Lead = '3D scene node with transforms, components, tags, physics setup, and play/render lifecycle.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'RenderKind'
      Sig = 'public RenderKind RenderKind { get; set; }'
      Summary = 'Propagates to child GraphNodes; dirties renderer caches.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PhysicsType'
      Sig = 'public PhysicsType PhysicsType { get; set; }'
      Summary = 'Physics shape type (default None).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsStatic'
      Sig = 'public bool IsStatic { get; set; }'
      Summary = 'Static physics flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PhysicsBodyID'
      Sig = 'public BodyID? PhysicsBodyID { get; set; }'
      Summary = 'Jolt body id.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'CollisionLayer'
      Sig = 'public ushort CollisionLayer { get; set; }'
      Summary = 'Collision layer (default 1).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsVisible'
      Sig = 'public bool IsVisible { get; set; }'
      Summary = 'Visibility; gates Render().'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PhysicsEnabled'
      Sig = 'public bool PhysicsEnabled { get; set; }'
      Summary = 'Physics enable flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'UpdateEnabled'
      Sig = 'public bool UpdateEnabled { get; set; }'
      Summary = 'If false, Update returns early.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'GameplayTags'
      Sig = 'public IReadOnlyCollection<string> GameplayTags { get; }'
      Summary = 'Gameplay tags for FindNodesWithTag / HasTag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsArmatureNode'
      Sig = 'public bool IsArmatureNode { get; set; }'
      Summary = 'Affects LocalRotation / matrix combine with OffsetRotationMatrix.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'OffsetRotationMatrix'
      Sig = 'public Matrix4 OffsetRotationMatrix { get; set; }'
      Summary = 'Armature offset rotation.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BVHDirty'
      Sig = 'public bool BVHDirty { get; }'
      Summary = 'BVH dirty flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Graph'
      Sig = 'public GameGraph? Graph { get; }'
      Summary = 'Owning graph.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'LocalPosition'
      Sig = 'public Vector3 LocalPosition { get; set; }'
      Summary = 'Local translation; dirties local matrix.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'LocalRotation'
      Sig = 'public Matrix4 LocalRotation { get; set; }'
      Summary = 'Local rotation matrix.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'EulerRotation'
      Sig = 'public Vector3 EulerRotation { get; set; }'
      Summary = 'Local rotation as pitch/yaw/roll degrees.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'LocalScale'
      Sig = 'public Vector3 LocalScale { get; set; }'
      Summary = 'Local scale.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'LogicGraph'
      Sig = 'public EditorGraph? LogicGraph { get; set; }'
      Summary = 'Visual logic graph asset.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsPlaying'
      Sig = 'public bool IsPlaying { get; }'
      Summary = 'Play-mode flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'LocalMatrix'
      Sig = 'public Matrix4 LocalMatrix { get; }'
      Summary = 'Cached scale * rotation * translation.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'WorldMatrix'
      Sig = 'public Matrix4 WorldMatrix { get; }'
      Summary = 'Current world transform.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PrevWorldMatrix'
      Sig = 'public Matrix4 PrevWorldMatrix { get; }'
      Summary = 'Previous-frame world matrix.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HasMoved'
      Sig = 'public bool HasMoved { get; set; }'
      Summary = 'Moved/dirty transform flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'WorldPosition'
      Sig = 'public Vector3 WorldPosition { get; }'
      Summary = 'World translation from WorldMatrix (hides GameObject 2D).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'WorldRotation'
      Sig = 'public Matrix4 WorldRotation { get; }'
      Summary = 'World rotation matrix (hides GameObject float).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Forward'
      Sig = 'public Vector3 Forward { get; }'
      Summary = 'World forward = -WorldMatrix.Row2.Xyz.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Right'
      Sig = 'public Vector3 Right { get; }'
      Summary = 'World right = WorldMatrix.Row0.Xyz.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Components'
      Sig = 'public IEnumerable<NodeComponent> Components { get; }'
      Summary = 'Children that are NodeComponent.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'AddTag'
      Sig = 'public void AddTag(string tag)'
      Summary = 'Adds trimmed tag (case-insensitive); no-op if whitespace.'
      Params = @(
        @{ Name = 'tag'; Type = 'string'; Default = $null; Desc = 'Gameplay tag string (trimmed; compared case-insensitively).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RemoveTag'
      Sig = 'public void RemoveTag(string tag)'
      Summary = 'Removes tag.'
      Params = @(
        @{ Name = 'tag'; Type = 'string'; Default = $null; Desc = 'Gameplay tag string (trimmed; compared case-insensitively).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'HasTag'
      Sig = 'public bool HasTag(string tag)'
      Summary = 'True if tag present.'
      Params = @(
        @{ Name = 'tag'; Type = 'string'; Default = $null; Desc = 'Gameplay tag string (trimmed; compared case-insensitively).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ClearTags'
      Sig = 'public void ClearTags()'
      Summary = 'Clears all tags.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnCollisionEntered'
      Sig = 'public void OnCollisionEntered(GraphNode other)'
      Summary = 'Collision enter hook.'
      Params = @(
        @{ Name = 'other'; Type = 'GraphNode'; Default = $null; Desc = 'The other.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetLocalRotationFromAnimation'
      Sig = 'public void SetLocalRotationFromAnimation(Matrix4 value)'
      Summary = 'Sets animation-driven local rotation without armature euler sync path.'
      Params = @(
        @{ Name = 'value'; Type = 'Matrix4'; Default = $null; Desc = 'Input value to remap or ease.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Move'
      Sig = 'public void Move(Vector3 delta, TransformSpace space = TransformSpace.Local)'
      Summary = 'Translate in local or world space.'
      Params = @(
        @{ Name = 'delta'; Type = 'Vector3'; Default = $null; Desc = 'Translation delta this call.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.Local'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'UpdateWorldTransform'
      Sig = 'public void UpdateWorldTransform(Matrix4 parentMatrix)'
      Summary = 'Recomputes world matrix and recurses children.'
      Params = @(
        @{ Name = 'parentMatrix'; Type = 'Matrix4'; Default = $null; Desc = 'Parent world matrix used to recompute this node WorldMatrix.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ClearMovedFlag'
      Sig = 'public void ClearMovedFlag()'
      Summary = 'Clears HasMoved/BVHDirty recursively.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'AddChild'
      Sig = 'public void AddChild(GameObject child, bool preserveWorldTransform = true)'
      Summary = 'GraphNode-aware reparent; otherwise base.'
      Params = @(
        @{ Name = 'child'; Type = 'GameObject'; Default = $null; Desc = 'Child object to reparent or remove.' }
        @{ Name = 'preserveWorldTransform'; Type = 'bool'; Default = 'true'; Desc = 'When true, keep world transform after reparent.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AttachChildPreserveWorld'
      Sig = 'public void AttachChildPreserveWorld(GraphNode childNode)'
      Summary = 'Editor reparent preserving world position/rotation.'
      Params = @(
        @{ Name = 'childNode'; Type = 'GraphNode'; Default = $null; Desc = 'Child GraphNode.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RemoveChild'
      Sig = 'public void RemoveChild(GameObject child)'
      Summary = 'Unparents GraphNode keeping world transform; clears graph.'
      Params = @(
        @{ Name = 'child'; Type = 'GameObject'; Default = $null; Desc = 'Child object to reparent or remove.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddComponent'
      Sig = 'public T AddComponent<T>() where T : NodeComponent, new()'
      Summary = 'Creates and attaches component.'
      Params = @(
        @{ Name = 'NodeComponent'; Type = ') where T :'; Default = $null; Desc = 'The node component.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddComponent'
      Sig = 'public void AddComponent(NodeComponent component)'
      Summary = 'Adds as child and calls OnAttach().'
      Params = @(
        @{ Name = 'component'; Type = 'NodeComponent'; Default = $null; Desc = 'Component instance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetComponent'
      Sig = 'public T? GetComponent<T>() where T : NodeComponent'
      Summary = 'First matching component or null.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetComponents'
      Sig = 'public IEnumerable<T> GetComponents<T>() where T : NodeComponent'
      Summary = 'All matching components.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'RemoveComponent'
      Sig = 'public void RemoveComponent(NodeComponent component)'
      Summary = 'OnDetach then remove if present.'
      Params = @(
        @{ Name = 'component'; Type = 'NodeComponent'; Default = $null; Desc = 'Component instance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Update'
      Sig = 'public void Update(float dt)'
      Summary = 'If enabled: base.Update, then logic-graph OnTick when playing.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Play'
      Sig = 'public void Play()'
      Summary = 'Sets playing; inits logic context; recurses children.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Stop'
      Sig = 'public void Stop()'
      Summary = 'Clears playing; recurses stop.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'PlayAnimation'
      Sig = 'public void PlayAnimation(string name)'
      Summary = 'Forwards to AnimatorComponent if present.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetMaterial'
      Sig = 'public void SetMaterial(Material material)'
      Summary = 'Recursively sets material on mesh components.'
      Params = @(
        @{ Name = 'material'; Type = 'Material'; Default = $null; Desc = 'Material applied recursively to mesh components.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Render'
      Sig = 'public void Render()'
      Summary = 'If visible: renders enabled components then children.'
      Params = @()
    }
    )
  }
  @{
    Id = 'gamenode'
    TypeName = 'GameNode'
    Namespace = 'Virtual3D.World'
    Inherits = 'GraphNode'
    InheritsHref = 'graphnode.html'
    Lead = 'Gameplay entity base: mesh helpers, orientation, raycasts, motion, and physics impulses.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'SkeletalMeshPath'
      Sig = 'public string? SkeletalMeshPath { get; }'
      Summary = 'Path to skeletal mesh.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'StaticMeshPath'
      Sig = 'public string? StaticMeshPath { get; }'
      Summary = 'Path to static mesh.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BlendSpacePath'
      Sig = 'public string? BlendSpacePath { get; }'
      Summary = 'Path to blend space asset.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Up'
      Sig = 'public Vector3 Up { get; }'
      Summary = 'World-space up (+Y) from WorldMatrix.Row1.Xyz.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BlendSpaceCoord'
      Sig = 'public Vector2 BlendSpaceCoord { get; set; }'
      Summary = 'Target 2D sample in active blend space.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BlendSpaceCoordCurrent'
      Sig = 'public Vector2 BlendSpaceCoordCurrent { get; }'
      Summary = 'Current smoothed blend-space sample.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'LinearVelocity'
      Sig = 'public Vector3 LinearVelocity { get; set; }'
      Summary = 'Jolt linear velocity via PhysicsBodyID.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'AngularVelocity'
      Sig = 'public Vector3 AngularVelocity { get; set; }'
      Summary = 'Jolt angular velocity.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnInit'
      Sig = 'public void OnInit()'
      Summary = 'Called when scene starts or on drag-drop into viewport.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Play'
      Sig = 'public void Play()'
      Summary = 'On first play: SaveState, base.Play, then OnInit.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Stop'
      Sig = 'public void Stop()'
      Summary = 'base.Stop; if was playing, RestoreState.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Update'
      Sig = 'public void Update(float dt)'
      Summary = 'Calls base.Update(dt).'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetChild'
      Sig = 'public T? GetChild<T>() where T : GraphNode'
      Summary = 'First direct child of type T.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetChildList'
      Sig = 'public List<T> GetChildList<T>() where T : GraphNode'
      Summary = 'Every direct child of type T.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetComponent'
      Sig = 'public T? GetComponent<T>() where T : NodeComponent'
      Summary = 'First component of type T (re-exposed).'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetComponentList'
      Sig = 'public List<T> GetComponentList<T>() where T : NodeComponent'
      Summary = 'Every component of type T.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'FindChild'
      Sig = 'public T? FindChild<T>() where T : GraphNode'
      Summary = 'First descendant depth-first, or null.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'FindChildList'
      Sig = 'public List<T> FindChildList<T>() where T : GraphNode'
      Summary = 'All descendants of type T.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'FindChildByName'
      Sig = 'public GraphNode? FindChildByName(string name)'
      Summary = 'Recursive case-insensitive name search.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FindComponent'
      Sig = 'public T? FindComponent<T>() where T : NodeComponent'
      Summary = 'First component on this node or any descendant.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetOrAddComponent'
      Sig = 'public T GetOrAddComponent<T>() where T : NodeComponent, new()'
      Summary = 'Gets existing or AddComponent<T>().'
      Params = @(
        @{ Name = 'NodeComponent'; Type = ') where T :'; Default = $null; Desc = 'The node component.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TransformPosition'
      Sig = 'public Vector3 TransformPosition(Vector3 position, TransformSpace space = TransformSpace.Local)'
      Summary = 'Local to world or world to local point.'
      Params = @(
        @{ Name = 'position'; Type = 'Vector3'; Default = $null; Desc = 'Position (local or world depending on the API).' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.Local'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TransformVector'
      Sig = 'public Vector3 TransformVector(Vector3 vector, TransformSpace space = TransformSpace.Local)'
      Summary = 'Free vector with scale, no translation.'
      Params = @(
        @{ Name = 'vector'; Type = 'Vector3'; Default = $null; Desc = 'Free vector (scaled; no translation).' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.Local'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TransformNormal'
      Sig = 'public Vector3 TransformNormal(Vector3 normal, TransformSpace space = TransformSpace.Local)'
      Summary = 'Normal via inverse-transpose; renormalized.'
      Params = @(
        @{ Name = 'normal'; Type = 'Vector3'; Default = $null; Desc = 'Surface normal (uses inverse-transpose when transforming).' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.Local'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TransformDirection'
      Sig = 'public Vector3 TransformDirection(Vector3 direction, TransformSpace space = TransformSpace.Local)'
      Summary = 'Rotation-only direction; renormalized.'
      Params = @(
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.Local'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'InverseTransformPosition'
      Sig = 'public Vector3 InverseTransformPosition(Vector3 worldPosition)'
      Summary = 'World point to local.'
      Params = @(
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'InverseTransformVector'
      Sig = 'public Vector3 InverseTransformVector(Vector3 worldVector)'
      Summary = 'World vector to local with scale.'
      Params = @(
        @{ Name = 'worldVector'; Type = 'Vector3'; Default = $null; Desc = 'The world vector.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'InverseTransformNormal'
      Sig = 'public Vector3 InverseTransformNormal(Vector3 worldNormal)'
      Summary = 'World normal to local.'
      Params = @(
        @{ Name = 'worldNormal'; Type = 'Vector3'; Default = $null; Desc = 'The world normal.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'InverseTransformDirection'
      Sig = 'public Vector3 InverseTransformDirection(Vector3 worldDirection)'
      Summary = 'World direction to local, rotation only.'
      Params = @(
        @{ Name = 'worldDirection'; Type = 'Vector3'; Default = $null; Desc = 'World-space direction.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetRelativePosition'
      Sig = 'public Vector3 GetRelativePosition(Vector3 worldPosition, TransformSpace space = TransformSpace.Local)'
      Summary = 'Relative location: local coords or world offset.'
      Params = @(
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.Local'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetDirectionTo'
      Sig = 'public Vector3 GetDirectionTo(Vector3 worldTarget, TransformSpace space = TransformSpace.World)'
      Summary = 'Direction toward target; zero if coincident.'
      Params = @(
        @{ Name = 'worldTarget'; Type = 'Vector3'; Default = $null; Desc = 'World-space target position.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.World'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetDistanceTo'
      Sig = 'public float GetDistanceTo(Vector3 worldPosition)'
      Summary = 'World-space distance.'
      Params = @(
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetDistanceSquaredTo'
      Sig = 'public float GetDistanceSquaredTo(Vector3 worldPosition)'
      Summary = 'Squared distance.'
      Params = @(
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetWorldPosition'
      Sig = 'public void SetWorldPosition(Vector3 worldPosition)'
      Summary = 'Sets world position via parent inverse; refreshes transform.'
      Params = @(
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetWorldRotation'
      Sig = 'public void SetWorldRotation(Quaternion worldRotation)'
      Summary = 'World rotation quaternion to local.'
      Params = @(
        @{ Name = 'worldRotation'; Type = 'Quaternion'; Default = $null; Desc = 'World-space rotation.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetWorldRotation'
      Sig = 'public void SetWorldRotation(Matrix4 worldRotation)'
      Summary = 'Uses matrix rotational part.'
      Params = @(
        @{ Name = 'worldRotation'; Type = 'Matrix4'; Default = $null; Desc = 'World-space rotation.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AlignToVector'
      Sig = 'public void AlignToVector(Vector3 direction, TransformSpace space = TransformSpace.World)'
      Summary = 'Local Y along direction; twist from current forward.'
      Params = @(
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.World'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AlignToVector'
      Sig = 'public void AlignToVector(Vector3 direction, Vector3 twistReference, TransformSpace space = TransformSpace.World)'
      Summary = 'Same with explicit twist reference.'
      Params = @(
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'twistReference'; Type = 'Vector3'; Default = $null; Desc = 'Optional vector that resolves roll around the aligned axis.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.World'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AlignToPoint'
      Sig = 'public void AlignToPoint(Vector3 worldTarget)'
      Summary = 'Local +Y toward world target.'
      Params = @(
        @{ Name = 'worldTarget'; Type = 'Vector3'; Default = $null; Desc = 'World-space target position.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FaceDirection'
      Sig = 'public void FaceDirection(Vector3 direction, TransformSpace space = TransformSpace.World)'
      Summary = 'Forward (-Z) along direction; prefer world +Y up.'
      Params = @(
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.World'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LookAt'
      Sig = 'public void LookAt(Vector3 worldTarget)'
      Summary = 'Forward at world target.'
      Params = @(
        @{ Name = 'worldTarget'; Type = 'Vector3'; Default = $null; Desc = 'World-space target position.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LookAt'
      Sig = 'public void LookAt(Vector3 worldTarget, Vector3 worldUp)'
      Summary = 'Forward at target with up hint.'
      Params = @(
        @{ Name = 'worldTarget'; Type = 'Vector3'; Default = $null; Desc = 'World-space target position.' }
        @{ Name = 'worldUp'; Type = 'Vector3'; Default = $null; Desc = 'World up hint for roll when looking at a target.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AlignAxisToVector'
      Sig = 'public void AlignAxisToVector(Vector3 localAxis, Vector3 direction, Vector3? twistReference = null)'
      Summary = 'Align chosen local axis to world direction.'
      Params = @(
        @{ Name = 'localAxis'; Type = 'Vector3'; Default = $null; Desc = 'Axis expressed in this node local space.' }
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'twistReference'; Type = 'Vector3?'; Default = 'null'; Desc = 'Optional vector that resolves roll around the aligned axis.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RotateAround'
      Sig = 'public void RotateAround(Vector3 worldAxis, float radians)'
      Summary = 'World-space rotation about axis through node origin.'
      Params = @(
        @{ Name = 'worldAxis'; Type = 'Vector3'; Default = $null; Desc = 'World-space rotation axis.' }
        @{ Name = 'radians'; Type = 'float'; Default = $null; Desc = 'Rotation angle in radians.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCast'
      Sig = 'public RayCastHit RayCast(Vector3 direction, float maxDistance, TransformSpace space = TransformSpace.Local)'
      Summary = 'Cast from world pos; own meshes ignored.'
      Params = @(
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'maxDistance'; Type = 'float'; Default = $null; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.Local'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCast'
      Sig = 'public bool RayCast(Vector3 direction, float maxDistance, out RayCastHit hit, TransformSpace space = TransformSpace.Local)'
      Summary = 'Same; returns hit.Hit.'
      Params = @(
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'maxDistance'; Type = 'float'; Default = $null; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
        @{ Name = 'hit'; Type = 'out RayCastHit'; Default = $null; Desc = 'Out parameter receiving the RayCastHit.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.Local'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCastTo'
      Sig = 'public RayCastHit RayCastTo(Vector3 worldEnd)'
      Summary = 'Cast to world end point.'
      Params = @(
        @{ Name = 'worldEnd'; Type = 'Vector3'; Default = $null; Desc = 'World-space end point of the cast segment.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCastTo'
      Sig = 'public RayCastHit RayCastTo(GraphNode target)'
      Summary = 'Cast toward target node; Miss if null.'
      Params = @(
        @{ Name = 'target'; Type = 'GraphNode'; Default = $null; Desc = 'Target GraphNode / actor.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCastUp'
      Sig = 'public RayCastHit RayCastUp(float maxDistance)'
      Summary = 'Local +Y cast.'
      Params = @(
        @{ Name = 'maxDistance'; Type = 'float'; Default = $null; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCastForward'
      Sig = 'public RayCastHit RayCastForward(float maxDistance)'
      Summary = 'Local Forward (-Z) cast.'
      Params = @(
        @{ Name = 'maxDistance'; Type = 'float'; Default = $null; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCastWorldUp'
      Sig = 'public RayCastHit RayCastWorldUp(float maxDistance)'
      Summary = 'World +Y cast.'
      Params = @(
        @{ Name = 'maxDistance'; Type = 'float'; Default = $null; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCastDown'
      Sig = 'public RayCastHit RayCastDown(float maxDistance)'
      Summary = 'World -Y cast.'
      Params = @(
        @{ Name = 'maxDistance'; Type = 'float'; Default = $null; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetStaticMesh'
      Sig = 'public void SetStaticMesh(string path)'
      Summary = 'Load static mesh via ResourceManager and attach.'
      Params = @(
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetSkeletalMesh'
      Sig = 'public void SetSkeletalMesh(string path)'
      Summary = 'Load skeletal mesh and attach.'
      Params = @(
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetBlendSpace'
      Sig = 'public bool SetBlendSpace(string blendSpacePath)'
      Summary = 'Load blend space onto skeletal mesh; requires SetSkeletalMesh first.'
      Params = @(
        @{ Name = 'blendSpacePath'; Type = 'string'; Default = $null; Desc = 'Path to a blend-space JSON asset.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'MoveToward'
      Sig = 'public void MoveToward(Vector3 worldTarget, float maxDistanceThisFrame)'
      Summary = 'Moves up to max distance toward world target.'
      Params = @(
        @{ Name = 'worldTarget'; Type = 'Vector3'; Default = $null; Desc = 'World-space target position.' }
        @{ Name = 'maxDistanceThisFrame'; Type = 'float'; Default = $null; Desc = 'Maximum distance to move this frame.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'MoveAlong'
      Sig = 'public void MoveAlong(Vector3 direction, float distance, TransformSpace space = TransformSpace.World)'
      Summary = 'Translates along direction.'
      Params = @(
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'distance'; Type = 'float'; Default = $null; Desc = 'Distance along the ray, orbit radius, or translation length.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = 'TransformSpace.World'; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RotateToward'
      Sig = 'public void RotateToward(Vector3 worldDirection, float maxRadiansThisFrame)'
      Summary = 'Slerps facing toward world direction.'
      Params = @(
        @{ Name = 'worldDirection'; Type = 'Vector3'; Default = $null; Desc = 'World-space direction.' }
        @{ Name = 'maxRadiansThisFrame'; Type = 'float'; Default = $null; Desc = 'Maximum rotation angle this frame (radians).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SmoothLookAt'
      Sig = 'public void SmoothLookAt(Vector3 worldTarget, float maxRadiansThisFrame)'
      Summary = 'RotateToward toward target from current position.'
      Params = @(
        @{ Name = 'worldTarget'; Type = 'Vector3'; Default = $null; Desc = 'World-space target position.' }
        @{ Name = 'maxRadiansThisFrame'; Type = 'float'; Default = $null; Desc = 'Maximum rotation angle this frame (radians).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Orbit'
      Sig = 'public void Orbit(GraphNode target, float yawRadiansDelta, float distance, float height = 0f)'
      Summary = 'Orbits target on XZ then LookAt target.'
      Params = @(
        @{ Name = 'target'; Type = 'GraphNode'; Default = $null; Desc = 'Target GraphNode / actor.' }
        @{ Name = 'yawRadiansDelta'; Type = 'float'; Default = $null; Desc = 'Yaw delta this frame in radians.' }
        @{ Name = 'distance'; Type = 'float'; Default = $null; Desc = 'Distance along the ray, orbit radius, or translation length.' }
        @{ Name = 'height'; Type = 'float'; Default = '0f'; Desc = 'Height offset (often along world +Y).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Follow'
      Sig = 'public void Follow(GraphNode target, Vector3 localOffset, float smoothing, float dt)'
      Summary = 'Damps world position toward target local offset in world.'
      Params = @(
        @{ Name = 'target'; Type = 'GraphNode'; Default = $null; Desc = 'Target GraphNode / actor.' }
        @{ Name = 'localOffset'; Type = 'Vector3'; Default = $null; Desc = 'Offset in the target node local space, transformed to world.' }
        @{ Name = 'smoothing'; Type = 'float'; Default = $null; Desc = 'Exponential damp factor; higher settles faster.' }
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SnapToGround'
      Sig = 'public void SnapToGround(float maxDistance = 1000f, float offset = 0f)'
      Summary = 'RayCastDown; place at hit + Y * offset.'
      Params = @(
        @{ Name = 'maxDistance'; Type = 'float'; Default = '1000f'; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
        @{ Name = 'offset'; Type = 'float'; Default = '0f'; Desc = 'Extra offset applied after a hit (often along +Y).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsGrounded'
      Sig = 'public bool IsGrounded(float probeDistance = 0.2f)'
      Summary = 'True if downward raycast hits.'
      Params = @(
        @{ Name = 'probeDistance'; Type = 'float'; Default = '0.2f'; Desc = 'Short downward probe distance for grounding checks.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AttachTo'
      Sig = 'public void AttachTo(GraphNode newParent, bool keepWorld = true)'
      Summary = 'Reparent; preserveWorldTransform = keepWorld.'
      Params = @(
        @{ Name = 'newParent'; Type = 'GraphNode'; Default = $null; Desc = 'New parent node to attach under.' }
        @{ Name = 'keepWorld'; Type = 'bool'; Default = 'true'; Desc = 'When true, preserve world transform across reparent.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Detach'
      Sig = 'public void Detach(bool keepWorld = true, bool addAsSceneRoot = true)'
      Summary = 'Unparent; optionally keep world and re-add as root.'
      Params = @(
        @{ Name = 'keepWorld'; Type = 'bool'; Default = 'true'; Desc = 'When true, preserve world transform across reparent.' }
        @{ Name = 'addAsSceneRoot'; Type = 'bool'; Default = 'true'; Desc = 'When true, Detach adds the node as a scene root.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddImpulse'
      Sig = 'public void AddImpulse(Vector3 impulse)'
      Summary = 'Linear impulse in world space.'
      Params = @(
        @{ Name = 'impulse'; Type = 'Vector3'; Default = $null; Desc = 'Linear impulse to apply.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddImpulse'
      Sig = 'public void AddImpulse(Vector3 impulse, TransformSpace space)'
      Summary = 'Local or world impulse.'
      Params = @(
        @{ Name = 'impulse'; Type = 'Vector3'; Default = $null; Desc = 'Linear impulse to apply.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = $null; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddForce'
      Sig = 'public void AddForce(Vector3 force)'
      Summary = 'Continuous force, world.'
      Params = @(
        @{ Name = 'force'; Type = 'Vector3'; Default = $null; Desc = 'Continuous force to apply.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddForce'
      Sig = 'public void AddForce(Vector3 force, TransformSpace space)'
      Summary = 'Local or world force.'
      Params = @(
        @{ Name = 'force'; Type = 'Vector3'; Default = $null; Desc = 'Continuous force to apply.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = $null; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddTorque'
      Sig = 'public void AddTorque(Vector3 torque)'
      Summary = 'Torque, world.'
      Params = @(
        @{ Name = 'torque'; Type = 'Vector3'; Default = $null; Desc = 'Torque to apply.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddTorque'
      Sig = 'public void AddTorque(Vector3 torque, TransformSpace space)'
      Summary = 'Local or world torque.'
      Params = @(
        @{ Name = 'torque'; Type = 'Vector3'; Default = $null; Desc = 'Torque to apply.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = $null; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddAngularImpulse'
      Sig = 'public void AddAngularImpulse(Vector3 angularImpulse)'
      Summary = 'Angular impulse, world.'
      Params = @(
        @{ Name = 'angularImpulse'; Type = 'Vector3'; Default = $null; Desc = 'Angular impulse to apply.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddAngularImpulse'
      Sig = 'public void AddAngularImpulse(Vector3 angularImpulse, TransformSpace space)'
      Summary = 'Local or world angular impulse.'
      Params = @(
        @{ Name = 'angularImpulse'; Type = 'Vector3'; Default = $null; Desc = 'Angular impulse to apply.' }
        @{ Name = 'space'; Type = 'TransformSpace'; Default = $null; Desc = 'TransformSpace.Local treats input in local axes; World uses world axes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'InvokeAfter'
      Sig = 'public int InvokeAfter(float seconds, Action action)'
      Summary = 'Delegates to SceneScheduler.InvokeAfter.'
      Params = @(
        @{ Name = 'seconds'; Type = 'float'; Default = $null; Desc = 'Delay or duration in seconds.' }
        @{ Name = 'action'; Type = 'Action'; Default = $null; Desc = 'Callback invoked when the timer or tween completes / fires.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TweenTo'
      Sig = 'public int TweenTo(Vector3 worldTarget, float duration, Action? onComplete = null)'
      Summary = 'Tweens world position with EaseInOutQuad.'
      Params = @(
        @{ Name = 'worldTarget'; Type = 'Vector3'; Default = $null; Desc = 'World-space target position.' }
        @{ Name = 'duration'; Type = 'float'; Default = $null; Desc = 'Duration in seconds.' }
        @{ Name = 'onComplete'; Type = 'Action?'; Default = 'null'; Desc = 'Optional completion callback (tween finished, or file path / null when cancelled).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TryUseCooldown'
      Sig = 'public bool TryUseCooldown(string name, float seconds)'
      Summary = 'Cooldown key Name.name.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
        @{ Name = 'seconds'; Type = 'float'; Default = $null; Desc = 'Delay or duration in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsOnCooldown'
      Sig = 'public bool IsOnCooldown(string name)'
      Summary = 'Checks cooldown Name.name.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    )
  }
  @{
    Id = 'renderkind'
    TypeName = 'RenderKind'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Per-node render path selection.'
    Members = @(
    @{
      Kind = 'enum'
      Name = 'RenderKind'
      Sig = 'public Rasterizer, Raytraced, RasterizerRT'
      Summary = 'Rasterizer, Raytraced, RasterizerRT'
      Params = @()
    }
    )
  }
  @{
    Id = 'transformspace'
    TypeName = 'TransformSpace'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Local vs world space for transform helpers.'
    Members = @(
    @{
      Kind = 'enum'
      Name = 'TransformSpace'
      Sig = 'public World, Local'
      Summary = 'World, Local'
      Params = @()
    }
    )
  }
  @{
    Id = 'physicstype'
    TypeName = 'PhysicsType'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Collision shape kind for GraphNode physics.'
    Members = @(
    @{
      Kind = 'enum'
      Name = 'PhysicsType'
      Sig = 'public Cube, Sphere, Capsule, TriMesh, Convex, None'
      Summary = 'Cube, Sphere, Capsule, TriMesh, Convex, None'
      Params = @()
    }
    )
  }
  @{
    Id = 'cameracomponent'
    TypeName = 'CameraComponent'
    Namespace = 'Virtual3D.World'
    Inherits = 'NodeComponent'
    InheritsHref = 'nodecomponent.html'
    Lead = 'Perspective camera component with optional depth of field.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'FieldOfView'
      Sig = 'public float FieldOfView { get; set; }'
      Summary = 'Vertical FOV in degrees (default 60).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'NearPlane'
      Sig = 'public float NearPlane { get; set; }'
      Summary = 'Near clip plane (default 0.1).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FarPlane'
      Sig = 'public float FarPlane { get; set; }'
      Summary = 'Far clip plane (default 1000).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'AspectRatio'
      Sig = 'public float AspectRatio { get; set; }'
      Summary = 'Width/height for projection (default 1.77).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'EnableDepthOfField'
      Sig = 'public bool EnableDepthOfField { get; set; }'
      Summary = 'Enable depth of field on this camera.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FocusDistance'
      Sig = 'public float FocusDistance { get; set; }'
      Summary = 'Eye-space focus distance.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FocusRange'
      Sig = 'public float FocusRange { get; set; }'
      Summary = 'Sharp range around focus plane.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'MaxBlurSize'
      Sig = 'public float MaxBlurSize { get; set; }'
      Summary = 'Max bokeh blur radius in pixels.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'DoFIntensity'
      Sig = 'public float DoFIntensity { get; set; }'
      Summary = 'Defocus blend strength 0-1.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'DoFSampleCount'
      Sig = 'public int DoFSampleCount { get; set; }'
      Summary = 'Bokeh gather sample count.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'IsPropertyVisible'
      Sig = 'public bool IsPropertyVisible(string propertyName)'
      Summary = 'Hides DoF props when disabled.'
      Params = @(
        @{ Name = 'propertyName'; Type = 'string'; Default = $null; Desc = 'Property name used by the inspector filter.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetViewMatrix'
      Sig = 'public Matrix4 GetViewMatrix()'
      Summary = 'Invert Owner.WorldMatrix (Identity if no owner).'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetProjectionMatrix'
      Sig = 'public Matrix4 GetProjectionMatrix()'
      Summary = 'Perspective FOV projection.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'ApplyToRenderer'
      Sig = 'public void ApplyToRenderer()'
      Summary = 'Push view/proj/camera planes to Renderer.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnUpdate'
      Sig = 'public void OnUpdate(float dt)'
      Summary = 'Calls base OnUpdate.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    )
  }
  @{
    Id = 'gamelight3d'
    TypeName = 'GameLight3D'
    Namespace = 'Virtual3D.World'
    Inherits = 'NodeComponent'
    InheritsHref = 'nodecomponent.html'
    Lead = 'Point, directional, or spot light with shadows and volumetric options.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'ShadowMapIdx'
      Sig = 'public int ShadowMapIdx { get; set; }'
      Summary = 'Shadow map slot index (-1 none).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Type'
      Sig = 'public Light3DType Type { get; set; }'
      Summary = 'Light type (default Point).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Color'
      Sig = 'public Vector3 Color { get; set; }'
      Summary = 'Light RGB color.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Intensity'
      Sig = 'public float Intensity { get; set; }'
      Summary = 'Light intensity.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Range'
      Sig = 'public float Range { get; set; }'
      Summary = 'Max range (not Directional).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'SourceRadius'
      Sig = 'public float SourceRadius { get; set; }'
      Summary = 'Physical source radius / penumbra.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'InnerAngle'
      Sig = 'public float InnerAngle { get; set; }'
      Summary = 'Spot inner cone degrees.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'OuterAngle'
      Sig = 'public float OuterAngle { get; set; }'
      Summary = 'Spot outer cone degrees.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HasSpecular'
      Sig = 'public bool HasSpecular { get; set; }'
      Summary = 'Specular highlights toggle.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'CastShadows'
      Sig = 'public bool CastShadows { get; set; }'
      Summary = 'Shadow casting toggle.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ShadowResolution'
      Sig = 'public int ShadowResolution { get; set; }'
      Summary = 'Shadow map resolution.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ShadowBias'
      Sig = 'public float ShadowBias { get; set; }'
      Summary = 'Shadow depth bias.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'EnableVolumetric'
      Sig = 'public bool EnableVolumetric { get; set; }'
      Summary = 'Volumetric light toggle.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Direction'
      Sig = 'public Vector3 Direction { get; }'
      Summary = 'World direction from Owner.Forward.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ShadowMap'
      Sig = 'public RenderTargetCube? ShadowMap { get; set; }'
      Summary = 'Cube shadow map RT.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnRender'
      Sig = 'public void OnRender()'
      Summary = 'No-op; weights collected elsewhere.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'IsPropertyVisible'
      Sig = 'public bool IsPropertyVisible(string propertyName)'
      Summary = 'Hides spot/range/radius by type.'
      Params = @(
        @{ Name = 'propertyName'; Type = 'string'; Default = $null; Desc = 'Property name used by the inspector filter.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Dispose'
      Sig = 'public void Dispose()'
      Summary = 'Disposes ShadowMap.'
      Params = @()
    }
    )
  }
  @{
    Id = 'light3dtype'
    TypeName = 'Light3DType'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Light kinds for GameLight3D.'
    Members = @(
    @{
      Kind = 'enum'
      Name = 'Light3DType'
      Sig = 'public Point, Directional, Spot'
      Summary = 'Point, Directional, Spot'
      Params = @()
    }
    )
  }
  @{
    Id = 'prefabgen'
    TypeName = 'PrefabGen'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Static factories for primitive mesh GraphNodes.'
    Members = @(
    @{
      Kind = 'method'
      Name = 'CreateCube'
      Sig = 'static GraphNode CreateCube(float size = 1)'
      Summary = 'Unit cube with StaticMesh and PBR.'
      Params = @(
        @{ Name = 'size'; Type = 'float'; Default = '1'; Desc = 'Primitive size (edge length or plane extent).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'CreateSphere'
      Sig = 'static GraphNode CreateSphere(float radius = 0.5, int segments = 32, int rings = 16)'
      Summary = 'UV sphere mesh node.'
      Params = @(
        @{ Name = 'radius'; Type = 'float'; Default = '0.5'; Desc = 'Sphere or search radius.' }
        @{ Name = 'segments'; Type = 'int'; Default = '32'; Desc = 'Longitude / radial segment count.' }
        @{ Name = 'rings'; Type = 'int'; Default = '16'; Desc = 'Latitude / height ring count.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'CreatePlane'
      Sig = 'static GraphNode CreatePlane(float size = 1)'
      Summary = 'Y-up plane mesh node.'
      Params = @(
        @{ Name = 'size'; Type = 'float'; Default = '1'; Desc = 'Primitive size (edge length or plane extent).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'CreateTorus'
      Sig = 'static GraphNode CreateTorus(float rMajor = 0.8, float rMinor = 0.2, int radialSegments = 32, int tubularSegments = 16)'
      Summary = 'Torus mesh node.'
      Params = @(
        @{ Name = 'rMajor'; Type = 'float'; Default = '0.8'; Desc = 'Torus major radius.' }
        @{ Name = 'rMinor'; Type = 'float'; Default = '0.2'; Desc = 'Torus minor radius.' }
        @{ Name = 'radialSegments'; Type = 'int'; Default = '32'; Desc = 'Segments around the torus major circle.' }
        @{ Name = 'tubularSegments'; Type = 'int'; Default = '16'; Desc = 'Segments around the torus tube.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'CreateCapsule'
      Sig = 'static GraphNode CreateCapsule(float radius = 0.3, float height = 1, int segments = 32, int rings = 16)'
      Summary = 'Capsule mesh node.'
      Params = @(
        @{ Name = 'radius'; Type = 'float'; Default = '0.3'; Desc = 'Sphere or search radius.' }
        @{ Name = 'height'; Type = 'float'; Default = '1'; Desc = 'Height offset (often along world +Y).' }
        @{ Name = 'segments'; Type = 'int'; Default = '32'; Desc = 'Longitude / radial segment count.' }
        @{ Name = 'rings'; Type = 'int'; Default = '16'; Desc = 'Latitude / height ring count.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'CreatePyramid'
      Sig = 'static GraphNode CreatePyramid(float width = 1, float height = 1)'
      Summary = 'Pyramid mesh node.'
      Params = @(
        @{ Name = 'width'; Type = 'float'; Default = '1'; Desc = 'Width dimension.' }
        @{ Name = 'height'; Type = 'float'; Default = '1'; Desc = 'Height offset (often along world +Y).' }
      )
    }
    )
  }
  @{
    Id = 'nodecomponent'
    TypeName = 'NodeComponent'
    Namespace = 'Virtual3D.World'
    Inherits = 'GameObject'
    InheritsHref = 'gameobject.html'
    Lead = 'Attachable component base with update/render hooks and render queue.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Owner'
      Sig = 'public GraphNode? Owner { get; }'
      Summary = 'Parent cast to GraphNode.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsEnabled'
      Sig = 'public bool IsEnabled { get; set; }'
      Summary = 'Gates OnUpdate via Update.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsVisible'
      Sig = 'public bool IsVisible { get; set; }'
      Summary = 'Visibility flag for rendering.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'EntityID'
      Sig = 'public int EntityID { get; set; }'
      Summary = 'ECS entity id (-1 default).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Queue'
      Sig = 'public RenderQueue Queue { get; set; }'
      Summary = 'Render queue (default Opaque).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'WorldAABB'
      Sig = 'public BoundingBox WorldAABB { get; set; }'
      Summary = 'World-space AABB.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnAttach'
      Sig = 'public void OnAttach()'
      Summary = 'Called when attached.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnDetach'
      Sig = 'public void OnDetach()'
      Summary = 'Called when detached.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnUpdate'
      Sig = 'public void OnUpdate(float dt)'
      Summary = 'Per-frame when enabled.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'OnRender'
      Sig = 'public void OnRender()'
      Summary = 'Render hook.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Update'
      Sig = 'public void Update(float dt)'
      Summary = 'Calls OnUpdate if enabled then base.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    )
  }
  @{
    Id = 'renderqueue'
    TypeName = 'RenderQueue'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Opaque vs transparent draw queue.'
    Members = @(
    @{
      Kind = 'enum'
      Name = 'RenderQueue'
      Sig = 'public Opaque, Transparent'
      Summary = 'Opaque, Transparent'
      Params = @()
    }
    )
  }
  @{
    Id = 'staticmeshcomponent'
    TypeName = 'StaticMeshComponent'
    Namespace = 'Virtual3D.World'
    Inherits = 'NodeComponent'
    InheritsHref = 'nodecomponent.html'
    Lead = 'Static mesh and material on a GraphNode.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Mesh'
      Sig = 'public Mesh? Mesh { get; set; }'
      Summary = 'Static mesh asset.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Material'
      Sig = 'public Material? Material { get; set; }'
      Summary = 'Surface material.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HasCustomMaterial'
      Sig = 'public bool HasCustomMaterial { get; set; }'
      Summary = 'Custom material flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ModelPath'
      Sig = 'public string? ModelPath { get; set; }'
      Summary = 'Source model path.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'MeshIndex'
      Sig = 'public int MeshIndex { get; set; }'
      Summary = 'Mesh index in model.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'RaytracedMaterial'
      Sig = 'public Material? RaytracedMaterial { get; set; }'
      Summary = 'RT material override.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnRender'
      Sig = 'public void OnRender()'
      Summary = 'Apply material and draw mesh.'
      Params = @()
    }
    )
  }
  @{
    Id = 'skeletalmeshcomponent'
    TypeName = 'SkeletalMeshComponent'
    Namespace = 'Virtual3D.World'
    Inherits = 'NodeComponent'
    InheritsHref = 'nodecomponent.html'
    Lead = 'Skinned mesh with bone matrices.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Mesh'
      Sig = 'public Mesh? Mesh { get; set; }'
      Summary = 'Skinned mesh.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Material'
      Sig = 'public Material? Material { get; set; }'
      Summary = 'Surface material.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HasCustomMaterial'
      Sig = 'public bool HasCustomMaterial { get; set; }'
      Summary = 'Custom material flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ModelPath'
      Sig = 'public string? ModelPath { get; set; }'
      Summary = 'Source model path.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'MeshIndex'
      Sig = 'public int MeshIndex { get; set; }'
      Summary = 'Mesh index in model.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'RaytracedMaterial'
      Sig = 'public Material? RaytracedMaterial { get; set; }'
      Summary = 'RT material override.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Skeleton'
      Sig = 'public Skeleton? Skeleton { get; set; }'
      Summary = 'Skeleton asset.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ModelRoot'
      Sig = 'public GraphNode? ModelRoot { get; set; }'
      Summary = 'Skinned model root node.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BoneOffset'
      Sig = 'public int BoneOffset { get; set; }'
      Summary = 'Bone matrix offset.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BoneNodes'
      Sig = 'public Dictionary<int, GraphNode> BoneNodes { get; set; }'
      Summary = 'Bone id to node map.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BoneMatrices'
      Sig = 'public Matrix4[] BoneMatrices { get; set; }'
      Summary = 'Skinning bone matrices.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnRender'
      Sig = 'public void OnRender()'
      Summary = 'Sets PBR skeletal uniforms and draws.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'UpdateBoneMatrices'
      Sig = 'public void UpdateBoneMatrices()'
      Summary = 'Rebuild bone matrices from BoneNodes.'
      Params = @()
    }
    )
  }
  @{
    Id = 'animatorcomponent'
    TypeName = 'AnimatorComponent'
    Namespace = 'Virtual3D.World'
    Inherits = 'NodeComponent'
    InheritsHref = 'nodecomponent.html'
    Lead = 'Named clip playback onto skeletal bone nodes.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Animations'
      Sig = 'public List<AnimationClip> Animations { get; }'
      Summary = 'Loaded animation clips.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'CurrentAnimation'
      Sig = 'public string CurrentAnimation { get; set; }'
      Summary = 'Active clip name.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'CurrentTime'
      Sig = 'public float CurrentTime { get; set; }'
      Summary = 'Playback time in ticks.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsPlaying'
      Sig = 'public bool IsPlaying { get; set; }'
      Summary = 'Playback enabled.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'PlayAnimation'
      Sig = 'public void PlayAnimation(string name)'
      Summary = 'Select clip, reset time, play.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'OnUpdate'
      Sig = 'public void OnUpdate(float dt)'
      Summary = 'Samples clip onto bone nodes.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    )
  }
  @{
    Id = 'blendspacecomponent'
    TypeName = 'BlendSpaceComponent'
    Namespace = 'Virtual3D.World'
    Inherits = 'NodeComponent'
    InheritsHref = 'nodecomponent.html'
    Lead = '2D blend-space sampler for skeletal animation.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'SamplePosition'
      Sig = 'public Vector2 SamplePosition { get; set; }'
      Summary = 'Current blend-space coords.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'TargetSamplePosition'
      Sig = 'public Vector2 TargetSamplePosition { get; set; }'
      Summary = 'Desired blend coords (eases).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'CoordSmoothSpeed'
      Sig = 'public float CoordSmoothSpeed { get; set; }'
      Summary = 'Blend-space units/sec easing.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsLoaded'
      Sig = 'public bool IsLoaded { get; }'
      Summary = 'Whether blend space loaded.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Load'
      Sig = 'public bool Load(string blendSpacePath, GraphNode meshRoot)'
      Summary = 'Load asset onto mesh root.'
      Params = @(
        @{ Name = 'blendSpacePath'; Type = 'string'; Default = $null; Desc = 'Path to a blend-space JSON asset.' }
        @{ Name = 'meshRoot'; Type = 'GraphNode'; Default = $null; Desc = 'The mesh root.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'OnUpdate'
      Sig = 'public void OnUpdate(float dt)'
      Summary = 'Update player or reset bind pose.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    )
  }
  @{
    Id = 'channel'
    TypeName = 'Channel'
    Namespace = 'Virtual3D.Audio'
    Inherits = $null
    InheritsHref = $null
    Lead = 'OpenAL playback channel returned by CurrentScene sound APIs.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'SourceId'
      Sig = 'public uint SourceId { get; }'
      Summary = 'OpenAL source handle.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Volume'
      Sig = 'public float Volume { get; set; }'
      Summary = 'Gain (>= 0).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Pitch'
      Sig = 'public float Pitch { get; set; }'
      Summary = 'Pitch (>= 0.0001).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Looping'
      Sig = 'public bool Looping { get; set; }'
      Summary = 'Loop playback.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsPlaying'
      Sig = 'public bool IsPlaying { get; }'
      Summary = 'True if SourceState.Playing.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Play'
      Sig = 'public void Play()'
      Summary = 'SourcePlay.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Pause'
      Sig = 'public void Pause()'
      Summary = 'SourcePause.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Stop'
      Sig = 'public void Stop()'
      Summary = 'SourceStop.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'BindBuffer'
      Sig = 'public void BindBuffer(uint bufferId)'
      Summary = 'Attach AL buffer.'
      Params = @(
        @{ Name = 'bufferId'; Type = 'uint'; Default = $null; Desc = 'The buffer id.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetWorldPosition'
      Sig = 'public void SetWorldPosition(Vector3 worldPosition, float maxDistance = 50)'
      Summary = 'Positional 3D audio.'
      Params = @(
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
        @{ Name = 'maxDistance'; Type = 'float'; Default = '50'; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Dispose'
      Sig = 'public void Dispose()'
      Summary = 'Stop and delete source.'
      Params = @()
    }
    )
  }
  @{
    Id = 'currentscene'
    TypeName = 'CurrentScene'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Static facade for the bound GameGraph, camera, queries, spawn, FX, and audio.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Graph'
      Sig = 'public GameGraph? Graph { get; }'
      Summary = 'Bound scene graph.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ActiveCamera'
      Sig = 'public CameraComponent? ActiveCamera { get; }'
      Summary = 'Bound active camera.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ViewportSize'
      Sig = 'public Vector2 ViewportSize { get; set; }'
      Summary = 'Fallback viewport for parameterless MousePick.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HasScene'
      Sig = 'public bool HasScene { get; }'
      Summary = 'True when Graph != null.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Bind'
      Sig = 'public void Bind(GameGraph? graph, CameraComponent? camera = null)'
      Summary = 'Bind graph and optionally camera.'
      Params = @(
        @{ Name = 'graph'; Type = 'GameGraph?'; Default = $null; Desc = 'Target GameGraph to bind or load into.' }
        @{ Name = 'camera'; Type = 'CameraComponent?'; Default = 'null'; Desc = 'CameraComponent to bind as ActiveCamera.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetActiveCamera'
      Sig = 'public void SetActiveCamera(CameraComponent? camera)'
      Summary = 'Set ActiveCamera only.'
      Params = @(
        @{ Name = 'camera'; Type = 'CameraComponent?'; Default = $null; Desc = 'CameraComponent to bind as ActiveCamera.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Clear'
      Sig = 'public void Clear()'
      Summary = 'Clear Graph and ActiveCamera.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'PreferGpuPicking'
      Sig = 'public void PreferGpuPicking()'
      Summary = 'Set Graph.PickingMode = GPU.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'RayCast'
      Sig = 'public RayCastHit RayCast(Vector3 from, Vector3 to)'
      Summary = 'Segment raycast.'
      Params = @(
        @{ Name = 'from'; Type = 'Vector3'; Default = $null; Desc = 'Segment / ray start.' }
        @{ Name = 'to'; Type = 'Vector3'; Default = $null; Desc = 'Segment end.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCast'
      Sig = 'public RayCastHit RayCast(Vector3 from, Vector3 to, IEnumerable<GraphNode>? ignoreNodes, bool ignoreSubtrees = true)'
      Summary = 'Raycast with ignores.'
      Params = @(
        @{ Name = 'from'; Type = 'Vector3'; Default = $null; Desc = 'Segment / ray start.' }
        @{ Name = 'to'; Type = 'Vector3'; Default = $null; Desc = 'Segment end.' }
        @{ Name = 'ignoreNodes'; Type = 'IEnumerable<GraphNode>?'; Default = $null; Desc = 'Nodes excluded from the query (and optionally their subtrees).' }
        @{ Name = 'ignoreSubtrees'; Type = 'bool'; Default = 'true'; Desc = 'When true, also ignore descendants of ignoreNodes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCast'
      Sig = 'public RayCastHit RayCast(Vector3 origin, Vector3 direction, float maxDistance, IEnumerable<GraphNode>? ignoreNodes = null, bool ignoreSubtrees = true)'
      Summary = 'Origin plus direction raycast.'
      Params = @(
        @{ Name = 'origin'; Type = 'Vector3'; Default = $null; Desc = 'Ray or probe origin.' }
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'maxDistance'; Type = 'float'; Default = $null; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
        @{ Name = 'ignoreNodes'; Type = 'IEnumerable<GraphNode>?'; Default = 'null'; Desc = 'Nodes excluded from the query (and optionally their subtrees).' }
        @{ Name = 'ignoreSubtrees'; Type = 'bool'; Default = 'true'; Desc = 'When true, also ignore descendants of ignoreNodes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCastBatch'
      Sig = 'public RayCastHit[] RayCastBatch(Vector3[] starts, Vector3[] ends)'
      Summary = 'Batch segment casts.'
      Params = @(
        @{ Name = 'starts'; Type = 'Vector3[]'; Default = $null; Desc = 'Parallel array of segment start points.' }
        @{ Name = 'ends'; Type = 'Vector3[]'; Default = $null; Desc = 'Parallel array of segment end points.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayCastBatch'
      Sig = 'public RayCastHit[] RayCastBatch(Vector3[] starts, Vector3[] ends, IEnumerable<GraphNode>? ignoreNodes, bool ignoreSubtrees = true)'
      Summary = 'Batch with ignores.'
      Params = @(
        @{ Name = 'starts'; Type = 'Vector3[]'; Default = $null; Desc = 'Parallel array of segment start points.' }
        @{ Name = 'ends'; Type = 'Vector3[]'; Default = $null; Desc = 'Parallel array of segment end points.' }
        @{ Name = 'ignoreNodes'; Type = 'IEnumerable<GraphNode>?'; Default = $null; Desc = 'Nodes excluded from the query (and optionally their subtrees).' }
        @{ Name = 'ignoreSubtrees'; Type = 'bool'; Default = 'true'; Desc = 'When true, also ignore descendants of ignoreNodes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'MousePick'
      Sig = 'public RayCastHit MousePick()'
      Summary = 'Pick at play/mouse position.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'MousePick'
      Sig = 'public RayCastHit MousePick(Vector2 screenPosition)'
      Summary = 'Pick at screen pos.'
      Params = @(
        @{ Name = 'screenPosition'; Type = 'Vector2'; Default = $null; Desc = 'Viewport / screen pixel position.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'MousePick'
      Sig = 'public RayCastHit MousePick(Vector2 screenPosition, IEnumerable<GraphNode>? ignoreNodes, bool ignoreSubtrees = true)'
      Summary = 'Pick with ignores.'
      Params = @(
        @{ Name = 'screenPosition'; Type = 'Vector2'; Default = $null; Desc = 'Viewport / screen pixel position.' }
        @{ Name = 'ignoreNodes'; Type = 'IEnumerable<GraphNode>?'; Default = $null; Desc = 'Nodes excluded from the query (and optionally their subtrees).' }
        @{ Name = 'ignoreSubtrees'; Type = 'bool'; Default = 'true'; Desc = 'When true, also ignore descendants of ignoreNodes.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TryScreenToWorldRay'
      Sig = 'public bool TryScreenToWorldRay(Vector2 screenPosition, out Vector3 origin, out Vector3 end)'
      Summary = 'Unproject pixel to world ray.'
      Params = @(
        @{ Name = 'screenPosition'; Type = 'Vector2'; Default = $null; Desc = 'Viewport / screen pixel position.' }
        @{ Name = 'origin'; Type = 'out Vector3'; Default = $null; Desc = 'Ray or probe origin.' }
        @{ Name = 'end'; Type = 'out Vector3'; Default = $null; Desc = 'The end.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'CameraPick'
      Sig = 'public RayCastHit CameraPick(Vector2 screenPosition)'
      Summary = 'Alias of MousePick.'
      Params = @(
        @{ Name = 'screenPosition'; Type = 'Vector2'; Default = $null; Desc = 'Viewport / screen pixel position.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'CameraRayCast'
      Sig = 'public RayCastHit CameraRayCast(float maxDistance = 10000)'
      Summary = 'Cast along camera forward.'
      Params = @(
        @{ Name = 'maxDistance'; Type = 'float'; Default = '10000'; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Tick'
      Sig = 'public void Tick(float dt)'
      Summary = 'SceneScheduler and DebugDraw tick.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FindNode'
      Sig = 'public T? FindNode<T>() where T : GraphNode'
      Summary = 'First node of type.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'FindNodes'
      Sig = 'public List<T> FindNodes<T>() where T : GraphNode'
      Summary = 'All nodes of type.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'FindNodeByName'
      Sig = 'public GraphNode? FindNodeByName(string name, bool recursive = true)'
      Summary = 'Find by name (case-insensitive).'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
        @{ Name = 'recursive'; Type = 'bool'; Default = 'true'; Desc = 'Search nested children when true.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FindNodesWithTag'
      Sig = 'public List<GraphNode> FindNodesWithTag(string tag)'
      Summary = 'All tagged nodes.'
      Params = @(
        @{ Name = 'tag'; Type = 'string'; Default = $null; Desc = 'Gameplay tag string (trimmed; compared case-insensitively).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FindNearest'
      Sig = 'public T? FindNearest<T>(Vector3 worldPosition, float maxDistance = float.MaxValue) where T : GraphNode'
      Summary = 'Nearest of type.'
      Params = @(
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
        @{ Name = 'maxDistance'; Type = 'float'; Default = 'float.MaxValue'; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FindInRadius'
      Sig = 'public List<T> FindInRadius<T>(Vector3 worldPosition, float radius) where T : GraphNode'
      Summary = 'Nodes in sphere.'
      Params = @(
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
        @{ Name = 'radius'; Type = 'float'; Default = $null; Desc = 'Sphere or search radius.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'OverlapSphere'
      Sig = 'public List<GraphNode> OverlapSphere(Vector3 center, float radius, IEnumerable<GraphNode>? ignoreNodes = null)'
      Summary = 'AABB vs sphere.'
      Params = @(
        @{ Name = 'center'; Type = 'Vector3'; Default = $null; Desc = 'World-space center.' }
        @{ Name = 'radius'; Type = 'float'; Default = $null; Desc = 'Sphere or search radius.' }
        @{ Name = 'ignoreNodes'; Type = 'IEnumerable<GraphNode>?'; Default = 'null'; Desc = 'Nodes excluded from the query (and optionally their subtrees).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'OverlapBox'
      Sig = 'public List<GraphNode> OverlapBox(Vector3 center, Vector3 halfExtents, IEnumerable<GraphNode>? ignoreNodes = null)'
      Summary = 'AABB vs box.'
      Params = @(
        @{ Name = 'center'; Type = 'Vector3'; Default = $null; Desc = 'World-space center.' }
        @{ Name = 'halfExtents'; Type = 'Vector3'; Default = $null; Desc = 'Axis-aligned box half-size.' }
        @{ Name = 'ignoreNodes'; Type = 'IEnumerable<GraphNode>?'; Default = 'null'; Desc = 'Nodes excluded from the query (and optionally their subtrees).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'HasLineOfSight'
      Sig = 'public bool HasLineOfSight(Vector3 from, Vector3 to, IEnumerable<GraphNode>? ignoreNodes = null)'
      Summary = 'No hit between points.'
      Params = @(
        @{ Name = 'from'; Type = 'Vector3'; Default = $null; Desc = 'Segment / ray start.' }
        @{ Name = 'to'; Type = 'Vector3'; Default = $null; Desc = 'Segment end.' }
        @{ Name = 'ignoreNodes'; Type = 'IEnumerable<GraphNode>?'; Default = 'null'; Desc = 'Nodes excluded from the query (and optionally their subtrees).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'HasLineOfSight'
      Sig = 'public bool HasLineOfSight(GraphNode from, GraphNode to)'
      Summary = 'LOS between nodes.'
      Params = @(
        @{ Name = 'from'; Type = 'GraphNode'; Default = $null; Desc = 'Segment / ray start.' }
        @{ Name = 'to'; Type = 'GraphNode'; Default = $null; Desc = 'Segment end.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GroundCast'
      Sig = 'public RayCastHit GroundCast(Vector3 origin, float maxDistance = 1000)'
      Summary = 'Downward cast -Y.'
      Params = @(
        @{ Name = 'origin'; Type = 'Vector3'; Default = $null; Desc = 'Ray or probe origin.' }
        @{ Name = 'maxDistance'; Type = 'float'; Default = '1000'; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TryGetGround'
      Sig = 'public bool TryGetGround(Vector3 origin, out RayCastHit hit, float maxDistance = 1000)'
      Summary = 'GroundCast plus Hit.'
      Params = @(
        @{ Name = 'origin'; Type = 'Vector3'; Default = $null; Desc = 'Ray or probe origin.' }
        @{ Name = 'hit'; Type = 'out RayCastHit'; Default = $null; Desc = 'Out parameter receiving the RayCastHit.' }
        @{ Name = 'maxDistance'; Type = 'float'; Default = '1000'; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Spawn'
      Sig = 'public T Spawn<T>(Vector3? position = null, string? name = null) where T : GraphNode, new()'
      Summary = 'New root of type.'
      Params = @(
        @{ Name = 'position'; Type = 'Vector3?'; Default = 'null'; Desc = 'Position (local or world depending on the API).' }
        @{ Name = 'name'; Type = 'string?'; Default = 'null) where T : GraphNode'; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SpawnModel'
      Sig = 'public GraphNode? SpawnModel(string modelPath, Vector3 position, string? name = null)'
      Summary = 'Load model as root.'
      Params = @(
        @{ Name = 'modelPath'; Type = 'string'; Default = $null; Desc = 'Path to an imported model asset.' }
        @{ Name = 'position'; Type = 'Vector3'; Default = $null; Desc = 'Position (local or world depending on the API).' }
        @{ Name = 'name'; Type = 'string?'; Default = 'null'; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'PlayFX'
      Sig = 'public ParticleFXNode? PlayFX(string fxAssetPath, Vector3 worldPosition, bool autoBegin = true)'
      Summary = 'Spawn ParticleFXNode.'
      Params = @(
        @{ Name = 'fxAssetPath'; Type = 'string'; Default = $null; Desc = 'Path to a *.particlefx.json document.' }
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
        @{ Name = 'autoBegin'; Type = 'bool'; Default = 'true'; Desc = 'When true, begin FX playback immediately after spawn.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Destroy'
      Sig = 'public void Destroy(GraphNode? node)'
      Summary = 'Remove from parent/roots.'
      Params = @(
        @{ Name = 'node'; Type = 'GraphNode?'; Default = $null; Desc = 'The node.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Load'
      Sig = 'public bool Load(string scenePath)'
      Summary = 'LoadScene into Graph.'
      Params = @(
        @{ Name = 'scenePath'; Type = 'string'; Default = $null; Desc = 'Path to a .scene file.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'PlaySound'
      Sig = 'public Channel? PlaySound(string path, float volume = 1)'
      Summary = '2D sound via Channel.'
      Params = @(
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
        @{ Name = 'volume'; Type = 'float'; Default = '1'; Desc = 'Playback volume (typically 0..1+).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'PlaySoundAt'
      Sig = 'public Channel? PlaySoundAt(string path, Vector3 worldPosition, float volume = 1, float maxDistance = 50)'
      Summary = '3D positioned sound.'
      Params = @(
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
        @{ Name = 'worldPosition'; Type = 'Vector3'; Default = $null; Desc = 'World-space position.' }
        @{ Name = 'volume'; Type = 'float'; Default = '1'; Desc = 'Playback volume (typically 0..1+).' }
        @{ Name = 'maxDistance'; Type = 'float'; Default = '50'; Desc = 'Maximum cast, travel, or audio attenuation distance.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsActionDown'
      Sig = 'public bool IsActionDown(string action)'
      Summary = 'Delegates GameInput.'
      Params = @(
        @{ Name = 'action'; Type = 'string'; Default = $null; Desc = 'Callback invoked when the timer or tween completes / fires.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsActionPressed'
      Sig = 'public bool IsActionPressed(string action)'
      Summary = 'Delegates GameInput.'
      Params = @(
        @{ Name = 'action'; Type = 'string'; Default = $null; Desc = 'Callback invoked when the timer or tween completes / fires.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetMoveAxes'
      Sig = 'public Vector2 GetMoveAxes()'
      Summary = 'GetMovement.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetLookAxes'
      Sig = 'public Vector2 GetLookAxes()'
      Summary = 'GetLook.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'CursorRayCast'
      Sig = 'public RayCastHit CursorRayCast()'
      Summary = 'MousePick().'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'AssertBound'
      Sig = 'public void AssertBound(string context = "CurrentScene")'
      Summary = 'Warn if graph/camera missing.'
      Params = @(
        @{ Name = 'context'; Type = 'string'; Default = '"CurrentScene"'; Desc = 'Log context string when asserting the scene is bound.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Shake'
      Sig = 'public void Shake(float amplitude, float durationSeconds)'
      Summary = 'Camera position tween shake.'
      Params = @(
        @{ Name = 'amplitude'; Type = 'float'; Default = $null; Desc = 'Shake strength.' }
        @{ Name = 'durationSeconds'; Type = 'float'; Default = $null; Desc = 'Duration in seconds.' }
      )
    }
    )
  }
  @{
    Id = 'gameinput'
    TypeName = 'GameInput'
    Namespace = 'Virtual3D.Input'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Low-level keys, buttons, axes, actions, and frame time.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'PlayViewportSize'
      Sig = 'public Vector2 PlayViewportSize { get; set; }'
      Summary = 'Play-mode viewport size.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PlayMousePosition'
      Sig = 'public Vector2 PlayMousePosition { get; set; }'
      Summary = 'Play-mode mouse coords.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ClipboardString'
      Sig = 'public string ClipboardString { get; set; }'
      Summary = 'Clipboard via hooks.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'MousePosition'
      Sig = 'public Vector2 MousePosition { get; }'
      Summary = 'MouseX, MouseY.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ScreenMousePosition'
      Sig = 'public Vector2 ScreenMousePosition { get; }'
      Summary = 'Desktop cursor pos.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'CurrentInputType'
      Sig = 'public InputType CurrentInputType { get; set; }'
      Summary = 'Active input type (default MouseKB).'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'MouseX'
      Sig = 'public float MouseX'
      Summary = 'Mouse X.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'MouseY'
      Sig = 'public float MouseY'
      Summary = 'Mouse Y.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'MouseDeltaX'
      Sig = 'public float MouseDeltaX'
      Summary = 'Mouse delta X.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'MouseDeltaY'
      Sig = 'public float MouseDeltaY'
      Summary = 'Mouse delta Y.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'ScreenMouseDeltaX'
      Sig = 'public float ScreenMouseDeltaX'
      Summary = 'Screen delta X.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'ScreenMouseDeltaY'
      Sig = 'public float ScreenMouseDeltaY'
      Summary = 'Screen delta Y.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'MouseButtons'
      Sig = 'public bool[] MouseButtons'
      Summary = 'Mouse button down states.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'TypedChars'
      Sig = 'public List<char> TypedChars'
      Summary = 'Chars typed this frame.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'Keys'
      Sig = 'public bool[] Keys'
      Summary = 'Key down states.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'DeltaTime'
      Sig = 'public float DeltaTime'
      Summary = 'Last Update dt.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'MouseScrollDelta'
      Sig = 'public Vector2 MouseScrollDelta'
      Summary = 'Scroll delta this frame.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'ScreenMouseX'
      Sig = 'public float ScreenMouseX'
      Summary = 'Desktop cursor X.'
      Params = @()
    }
    @{
      Kind = 'field'
      Name = 'ScreenMouseY'
      Sig = 'public float ScreenMouseY'
      Summary = 'Desktop cursor Y.'
      Params = @()
    }
    @{
      Kind = 'const'
      Name = 'DoubleClickThreshold'
      Sig = 'public float DoubleClickThreshold = 0.3'
      Summary = 'Double-click window seconds.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'PushCoordinateOffset'
      Sig = 'public void PushCoordinateOffset(Vector2 offset)'
      Summary = 'Push UI mouse offset.'
      Params = @(
        @{ Name = 'offset'; Type = 'Vector2'; Default = $null; Desc = 'Extra offset applied after a hit (often along +Y).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'PopCoordinateOffset'
      Sig = 'public void PopCoordinateOffset()'
      Summary = 'Pop UI mouse offset.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'BeginInputFrame'
      Sig = 'public void BeginInputFrame()'
      Summary = 'Bump input frame id.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'TryConsumeScrollDelta'
      Sig = 'public bool TryConsumeScrollDelta(out Vector2 delta)'
      Summary = 'Once-per-frame scroll consume.'
      Params = @(
        @{ Name = 'delta'; Type = 'out Vector2'; Default = $null; Desc = 'Translation delta this call.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Update'
      Sig = 'public void Update(float dt)'
      Summary = 'Advance prev-state / clear typed/scroll.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsButtonDown'
      Sig = 'public bool IsButtonDown(int button)'
      Summary = 'Mouse held.'
      Params = @(
        @{ Name = 'button'; Type = 'int'; Default = $null; Desc = 'Mouse button index.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsButtonPressed'
      Sig = 'public bool IsButtonPressed(int button)'
      Summary = 'Mouse down this frame.'
      Params = @(
        @{ Name = 'button'; Type = 'int'; Default = $null; Desc = 'Mouse button index.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsButtonReleased'
      Sig = 'public bool IsButtonReleased(int button)'
      Summary = 'Mouse up this frame.'
      Params = @(
        @{ Name = 'button'; Type = 'int'; Default = $null; Desc = 'Mouse button index.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsDoubleClicked'
      Sig = 'public bool IsDoubleClicked(int button)'
      Summary = 'Double-click this frame.'
      Params = @(
        @{ Name = 'button'; Type = 'int'; Default = $null; Desc = 'Mouse button index.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsKeyDown'
      Sig = 'public bool IsKeyDown(Keys key)'
      Summary = 'Key held.'
      Params = @(
        @{ Name = 'key'; Type = 'Keys'; Default = $null; Desc = 'Keyboard key.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsKeyPressed'
      Sig = 'public bool IsKeyPressed(Keys key)'
      Summary = 'Key down this frame.'
      Params = @(
        @{ Name = 'key'; Type = 'Keys'; Default = $null; Desc = 'Keyboard key.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetMovement'
      Sig = 'public Vector2 GetMovement()'
      Summary = 'WASD unit vector (MouseKB).'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetPrimary'
      Sig = 'public bool GetPrimary()'
      Summary = 'Primary fire/click pressed.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetLook'
      Sig = 'public Vector2 GetLook()'
      Summary = 'Look deltas (mouse).'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetAxisValue'
      Sig = 'public float GetAxisValue(string axisName)'
      Summary = 'Named axis (Horizontal/Vertical/Look*/Mouse*).'
      Params = @(
        @{ Name = 'axisName'; Type = 'string'; Default = $null; Desc = 'Named axis such as Horizontal, Vertical, LookX.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsActionDown'
      Sig = 'public bool IsActionDown(string actionName)'
      Summary = 'Jump/Fire/Interact held.'
      Params = @(
        @{ Name = 'actionName'; Type = 'string'; Default = $null; Desc = 'Named action such as Jump, Fire, Interact.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsActionPressed'
      Sig = 'public bool IsActionPressed(string actionName)'
      Summary = 'Jump/Fire/Interact pressed.'
      Params = @(
        @{ Name = 'actionName'; Type = 'string'; Default = $null; Desc = 'Named action such as Jump, Fire, Interact.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsActionReleased'
      Sig = 'public bool IsActionReleased(string actionName)'
      Summary = 'Jump/Fire/Interact released.'
      Params = @(
        @{ Name = 'actionName'; Type = 'string'; Default = $null; Desc = 'Named action such as Jump, Fire, Interact.' }
      )
    }
    )
  }
  @{
    Id = 'inputtype'
    TypeName = 'InputType'
    Namespace = 'Virtual3D.Input'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Nested GameInput device type.'
    Members = @(
    @{
      Kind = 'enum'
      Name = 'InputType'
      Sig = 'public X360, PS4, MouseKB'
      Summary = 'X360, PS4, MouseKB'
      Params = @()
    }
    )
  }
  @{
    Id = 'currentinput'
    TypeName = 'CurrentInput'
    Namespace = 'Virtual3D.Input'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Thin preferred input facade over GameInput and CurrentScene picking.'
    Members = @(
    @{
      Kind = 'method'
      Name = 'IsActionDown'
      Sig = 'public bool IsActionDown(string action)'
      Summary = 'Delegates GameInput.'
      Params = @(
        @{ Name = 'action'; Type = 'string'; Default = $null; Desc = 'Callback invoked when the timer or tween completes / fires.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsActionPressed'
      Sig = 'public bool IsActionPressed(string action)'
      Summary = 'Delegates GameInput.'
      Params = @(
        @{ Name = 'action'; Type = 'string'; Default = $null; Desc = 'Callback invoked when the timer or tween completes / fires.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsActionReleased'
      Sig = 'public bool IsActionReleased(string action)'
      Summary = 'Delegates GameInput.'
      Params = @(
        @{ Name = 'action'; Type = 'string'; Default = $null; Desc = 'Callback invoked when the timer or tween completes / fires.' }
      )
    }
    @{
      Kind = 'property'
      Name = 'Move'
      Sig = 'public Vector2 Move { get; }'
      Summary = 'GetMovement.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Look'
      Sig = 'public Vector2 Look { get; }'
      Summary = 'GetLook.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'MousePosition'
      Sig = 'public Vector2 MousePosition { get; }'
      Summary = 'PlayMouse or MousePosition.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'CursorPick'
      Sig = 'public RayCastHit CursorPick()'
      Summary = 'CurrentScene.MousePick(MousePosition).'
      Params = @()
    }
    )
  }
  @{
    Id = 'raycasthit'
    TypeName = 'RayCastHit'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Result of scene and GameNode raycasts.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Hit'
      Sig = 'public bool Hit { get; set; }'
      Summary = 'Whether ray hit something.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Distance'
      Sig = 'public float Distance { get; set; }'
      Summary = 'Hit distance (MaxValue if miss).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Fraction'
      Sig = 'public float Fraction { get; set; }'
      Summary = '0-1 along cast when Hit.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Position'
      Sig = 'public Vector3 Position { get; set; }'
      Summary = 'World hit position.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Normal'
      Sig = 'public Vector3 Normal { get; set; }'
      Summary = 'World surface normal.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'RayOrigin'
      Sig = 'public Vector3 RayOrigin { get; set; }'
      Summary = 'Cast origin.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'RayDirection'
      Sig = 'public Vector3 RayDirection { get; set; }'
      Summary = 'Cast direction.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HitNode'
      Sig = 'public GraphNode? HitNode { get; set; }'
      Summary = 'Hit graph node.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HitComponent'
      Sig = 'public NodeComponent? HitComponent { get; set; }'
      Summary = 'Hit component.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HitGameNode'
      Sig = 'public GameNode? HitGameNode { get; }'
      Summary = 'Nearest GameNode ancestor.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Miss'
      Sig = 'static RayCastHit Miss { get; }'
      Summary = 'Miss sentinel.'
      Params = @()
    }
    )
  }
  @{
    Id = 'particlefxnode'
    TypeName = 'ParticleFXNode'
    Namespace = 'Virtual3D.World'
    Inherits = 'GameNode'
    InheritsHref = 'gamenode.html'
    Lead = 'Hosts a *.particlefx.json asset in the scene graph.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'FxAssetPath'
      Sig = 'public string FxAssetPath { get; set; }'
      Summary = 'Path to *.particlefx.json.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Effects'
      Sig = 'public IReadOnlyList<ParticleEffectInstance> Effects { get; }'
      Summary = 'Hosted FX instances.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'IsParticleFxPath'
      Sig = 'static bool IsParticleFxPath(string? path)'
      Summary = 'True if particlefx.json.'
      Params = @(
        @{ Name = 'path'; Type = 'string?'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SuggestNodeName'
      Sig = 'static string SuggestNodeName(string assetPath)'
      Summary = 'Node name from asset file.'
      Params = @(
        @{ Name = 'assetPath'; Type = 'string'; Default = $null; Desc = 'The asset path.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Begin'
      Sig = 'public void Begin()'
      Summary = 'PlayOnce all layers.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Stop'
      Sig = 'public void Stop()'
      Summary = 'Stop all FX and base Stop.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'BindParticleSystem'
      Sig = 'public void BindParticleSystem(ParticleSystemManager? particles)'
      Summary = 'Register/unregister emitters.'
      Params = @(
        @{ Name = 'particles'; Type = 'ParticleSystemManager?'; Default = $null; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'PrepareForScenePlay'
      Sig = 'public void PrepareForScenePlay()'
      Summary = 'Clear Begin bookkeeping.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnInit'
      Sig = 'public void OnInit()'
      Summary = 'Honor SceneBeginMode per layer.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Update'
      Sig = 'public void Update(float dt)'
      Summary = 'SyncGpu and TickPlayback.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    )
  }
  @{
    Id = 'particleeffectinstance'
    TypeName = 'ParticleEffectInstance'
    Namespace = 'Virtual3D.Draw.Particles'
    Inherits = 'GameNode'
    InheritsHref = 'gamenode.html'
    Lead = 'Runtime particle FX instance with playback and graph helpers.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'TemplateId'
      Sig = 'public string TemplateId { get; set; }'
      Summary = 'Template id string.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PlaybackMode'
      Sig = 'public ParticleFxPlaybackMode PlaybackMode { get; set; }'
      Summary = 'Once/Loop (default Once).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'SceneBeginMode'
      Sig = 'public ParticleFxSceneBeginMode SceneBeginMode { get; set; }'
      Summary = 'Begin/Wait (default Begin).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsPlaying'
      Sig = 'public bool IsPlaying { get; }'
      Summary = 'Active playback cycle.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'TemplateName'
      Sig = 'public string TemplateName { get; set; }'
      Summary = 'Alias of Name.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsGraphRoot'
      Sig = 'public bool IsGraphRoot { get; }'
      Summary = 'True for editor graph root.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FxWorldPosition'
      Sig = 'public Vector3 FxWorldPosition { get; }'
      Summary = 'WorldPosition.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FxWorldRotation'
      Sig = 'public Quaternion FxWorldRotation { get; }'
      Summary = 'World rotation.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FxChildren'
      Sig = 'public IEnumerable<ParticleEffectInstance> FxChildren { get; }'
      Summary = 'Child FX instances.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FxParent'
      Sig = 'public ParticleEffectInstance? FxParent { get; }'
      Summary = 'Parent FX if any.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Emitters'
      Sig = 'public IReadOnlyList<GpuParticleEmitter> Emitters { get; }'
      Summary = 'GPU emitters list.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Position'
      Sig = 'public Vector3 Position { get; }'
      Summary = 'Alias WorldPosition.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Rotation'
      Sig = 'public Quaternion Rotation { get; }'
      Summary = 'Alias FxWorldRotation.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'CreateGraphRoot'
      Sig = 'static ParticleEffectInstance CreateGraphRoot(string name = "FX Root")'
      Summary = 'Hierarchy root (no emitters).'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = '"FX Root"'; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Register'
      Sig = 'public void Register(ParticleSystemManager particles)'
      Summary = 'Register emitters.'
      Params = @(
        @{ Name = 'particles'; Type = 'ParticleSystemManager'; Default = $null; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Unregister'
      Sig = 'public void Unregister(ParticleSystemManager particles)'
      Summary = 'Unregister emitters.'
      Params = @(
        @{ Name = 'particles'; Type = 'ParticleSystemManager'; Default = $null; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'UnregisterRecursive'
      Sig = 'public void UnregisterRecursive(ParticleSystemManager particles)'
      Summary = 'Unregister subtree.'
      Params = @(
        @{ Name = 'particles'; Type = 'ParticleSystemManager'; Default = $null; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'OnInit'
      Sig = 'public void OnInit()'
      Summary = 'Auto-play by SceneBeginMode.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'PlayOnce'
      Sig = 'public void PlayOnce(ParticleSystemManager? particles = null)'
      Summary = 'Start/restart playback.'
      Params = @(
        @{ Name = 'particles'; Type = 'ParticleSystemManager?'; Default = 'null'; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TickPlayback'
      Sig = 'public void TickPlayback(float dt, ParticleSystemManager? particles = null)'
      Summary = 'Advance playback clock.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
        @{ Name = 'particles'; Type = 'ParticleSystemManager?'; Default = 'null'; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsPlaybackCycleComplete'
      Sig = 'public bool IsPlaybackCycleComplete()'
      Summary = 'True when finished displaying.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'EstimatePlaybackCycleDuration'
      Sig = 'public float EstimatePlaybackCycleDuration()'
      Summary = 'Estimated cycle length.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'TickPlaybackRecursive'
      Sig = 'public void TickPlaybackRecursive(float dt, ParticleSystemManager? particles = null)'
      Summary = 'Tick graph tree.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
        @{ Name = 'particles'; Type = 'ParticleSystemManager?'; Default = 'null'; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'PlayOnceRecursive'
      Sig = 'public void PlayOnceRecursive(ParticleSystemManager? particles = null)'
      Summary = 'PlayOnce subtree.'
      Params = @(
        @{ Name = 'particles'; Type = 'ParticleSystemManager?'; Default = 'null'; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'StartPlaybackRecursive'
      Sig = 'public void StartPlaybackRecursive(ParticleSystemManager? particles = null)'
      Summary = 'Alias PlayOnceRecursive.'
      Params = @(
        @{ Name = 'particles'; Type = 'ParticleSystemManager?'; Default = 'null'; Desc = 'ParticleSystemManager used to register GPU emitters.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Stop'
      Sig = 'public void Stop()'
      Summary = 'Deactivate emitters.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'StopRecursive'
      Sig = 'public void StopRecursive()'
      Summary = 'Stop subtree.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Update'
      Sig = 'public void Update(float dt)'
      Summary = 'Sync transforms only.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetPosition'
      Sig = 'public void SetPosition(Vector3 worldPos)'
      Summary = 'Set world position and sync.'
      Params = @(
        @{ Name = 'worldPos'; Type = 'Vector3'; Default = $null; Desc = 'The world pos.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SetRotation'
      Sig = 'public void SetRotation(Quaternion worldRot)'
      Summary = 'Set world rotation and sync.'
      Params = @(
        @{ Name = 'worldRot'; Type = 'Quaternion'; Default = $null; Desc = 'The world rot.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SyncGpuEmitters'
      Sig = 'public void SyncGpuEmitters()'
      Summary = 'Force sync emitter origins.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'AttachChildPreserveWorld'
      Sig = 'public bool AttachChildPreserveWorld(ParticleEffectInstance child)'
      Summary = 'Parent preserving world transform.'
      Params = @(
        @{ Name = 'child'; Type = 'ParticleEffectInstance'; Default = $null; Desc = 'Child object to reparent or remove.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'DetachFromParent'
      Sig = 'public bool DetachFromParent()'
      Summary = 'Unparent from GraphNode.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'IsDescendantOf'
      Sig = 'public bool IsDescendantOf(ParticleEffectInstance ancestor)'
      Summary = 'Ancestry check.'
      Params = @(
        @{ Name = 'ancestor'; Type = 'ParticleEffectInstance'; Default = $null; Desc = 'The ancestor.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'EnumerateSelfAndDescendants'
      Sig = 'public IEnumerable<ParticleEffectInstance> EnumerateSelfAndDescendants()'
      Summary = 'DFS including self.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'EnumerateEffects'
      Sig = 'public IEnumerable<ParticleEffectInstance> EnumerateEffects()'
      Summary = 'Non-root descendants and self.'
      Params = @()
    }
    )
  }
  @{
    Id = 'particlefxplaybackmode'
    TypeName = 'ParticleFxPlaybackMode'
    Namespace = 'Virtual3D.Draw'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Once vs loop playback for ParticleEffectInstance.'
    Members = @(
    @{
      Kind = 'enum'
      Name = 'ParticleFxPlaybackMode'
      Sig = 'public Once, Loop'
      Summary = 'Once, Loop'
      Params = @()
    }
    )
  }
  @{
    Id = 'particlefxscenebeginmode'
    TypeName = 'ParticleFxSceneBeginMode'
    Namespace = 'Virtual3D.Draw'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Auto-begin vs wait on scene play.'
    Members = @(
    @{
      Kind = 'enum'
      Name = 'ParticleFxSceneBeginMode'
      Sig = 'public Begin, Wait'
      Summary = 'Begin, Wait'
      Params = @()
    }
    )
  }
  @{
    Id = 'resourcemanager'
    TypeName = 'ResourceManager'
    Namespace = 'Virtual3D.Core'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Script-facing load and path helpers for models, materials, textures, scenes, and FX.'
    Members = @(
    @{
      Kind = 'method'
      Name = 'ResolvePhysicalAssetPath'
      Sig = 'static string? ResolvePhysicalAssetPath(string path)'
      Summary = 'Resolve VFS/content path to physical path.'
      Params = @(
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LoadVFileText'
      Sig = 'static string? LoadVFileText(string path)'
      Summary = 'VFS/disk text load.'
      Params = @(
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LoadTexture'
      Sig = 'static Tex2D LoadTexture(string relativePath)'
      Summary = 'Load texture by content path.'
      Params = @(
        @{ Name = 'relativePath'; Type = 'string'; Default = $null; Desc = 'Project-relative asset path.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LoadModel'
      Sig = 'static ImportedModel? LoadModel(string relativePath, Shader? shaderBound = null)'
      Summary = 'Load imported model.'
      Params = @(
        @{ Name = 'relativePath'; Type = 'string'; Default = $null; Desc = 'Project-relative asset path.' }
        @{ Name = 'shaderBound'; Type = 'Shader?'; Default = 'null'; Desc = 'Optional shader bound while importing a model.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LoadMaterial'
      Sig = 'static UserMaterial? LoadMaterial(string path)'
      Summary = 'Compile/load UserMaterial from .cs.'
      Params = @(
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'PrepareUserMaterialForVulkan'
      Sig = 'static void PrepareUserMaterialForVulkan(UserMaterial material)'
      Summary = 'Resolve/compile SPIR-V for material.'
      Params = @(
        @{ Name = 'material'; Type = 'UserMaterial'; Default = $null; Desc = 'Material applied recursively to mesh components.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'EnsureUserMaterialTexturesReady'
      Sig = 'static void EnsureUserMaterialTexturesReady(UserMaterial material)'
      Summary = 'Import material textures to GPU.'
      Params = @(
        @{ Name = 'material'; Type = 'UserMaterial'; Default = $null; Desc = 'Material applied recursively to mesh components.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LoadParticleEffect'
      Sig = 'static ParticleEmitter? LoadParticleEffect(string path)'
      Summary = 'Load particle effect asset.'
      Params = @(
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LoadScene'
      Sig = 'static LoadSceneResult? LoadScene(GameGraph graph, string path, IGameRenderer? renderer = null)'
      Summary = 'Load scene into graph.'
      Params = @(
        @{ Name = 'graph'; Type = 'GameGraph'; Default = $null; Desc = 'Target GameGraph to bind or load into.' }
        @{ Name = 'path'; Type = 'string'; Default = $null; Desc = 'Asset path (project-relative or absolute).' }
        @{ Name = 'renderer'; Type = 'IGameRenderer?'; Default = 'null'; Desc = 'Draw2D or game renderer used for the call.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetState'
      Sig = 'static State? GetState(string name)'
      Summary = 'Find/compile/instantiate State script.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    )
  }
  @{
    Id = 'usermaterial'
    TypeName = 'UserMaterial'
    Namespace = 'Virtual3D.Draw'
    Inherits = 'Material'
    InheritsHref = 'material.html'
    Lead = 'Graph-exported / Vulkan user material.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Textures'
      Sig = 'public Dictionary<string, Tex2D> Textures { get; }'
      Summary = 'Named custom textures.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PostProcessSource'
      Sig = 'public Tex2D? PostProcessSource { get; set; }'
      Summary = 'uColorMap for post.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Time'
      Sig = 'public float Time { get; set; }'
      Summary = 'uTime accumulator.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'VulkanResolveSpvPath'
      Sig = 'public string? VulkanResolveSpvPath { get; set; }'
      Summary = 'Resolve .frag.spv path.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'VulkanChitSpvPath'
      Sig = 'public string? VulkanChitSpvPath { get; set; }'
      Summary = 'Closest-hit .rchit.spv path.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Apply'
      Sig = 'public void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)'
      Summary = 'No-op (Vulkan path).'
      Params = @(
        @{ Name = 'model'; Type = 'Matrix4'; Default = $null; Desc = 'The model.' }
        @{ Name = 'view'; Type = 'Matrix4'; Default = $null; Desc = 'The view.' }
        @{ Name = 'projection'; Type = 'Matrix4'; Default = $null; Desc = 'The projection.' }
        @{ Name = 'prevModel'; Type = 'Matrix4'; Default = $null; Desc = 'The prev model.' }
      )
    }
    )
  }
  @{
    Id = 'material'
    TypeName = 'Material'
    Namespace = 'Virtual3D.Draw'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Abstract material base with apply/bind hooks.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Shader'
      Sig = 'public Shader? Shader { get; set; }'
      Summary = 'Bound GL shader.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Name'
      Sig = 'public string Name { get; set; }'
      Summary = 'Material name.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FilePath'
      Sig = 'public string? FilePath { get; set; }'
      Summary = 'Source file path.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsPostProcess'
      Sig = 'public bool IsPostProcess { get; set; }'
      Summary = 'Post-process material flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'MaterialId'
      Sig = 'public uint MaterialId { get; }'
      Summary = 'Unique material id.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Pipeline'
      Sig = 'public Pipeline Pipeline { get; }'
      Summary = 'Vulkan pipeline.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PipelineLayout'
      Sig = 'public PipelineLayout PipelineLayout { get; }'
      Summary = 'Vulkan pipeline layout.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Apply'
      Sig = 'abstract void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)'
      Summary = 'Bind per-draw state.'
      Params = @(
        @{ Name = 'model'; Type = 'Matrix4'; Default = $null; Desc = 'The model.' }
        @{ Name = 'view'; Type = 'Matrix4'; Default = $null; Desc = 'The view.' }
        @{ Name = 'projection'; Type = 'Matrix4'; Default = $null; Desc = 'The projection.' }
        @{ Name = 'prevModel'; Type = 'Matrix4'; Default = $null; Desc = 'The prev model.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ApplyBase'
      Sig = 'public void ApplyBase(Matrix4 view, Matrix4 projection, Vector2 currentJitter, Vector2 prevJitter)'
      Summary = 'Shared uniforms.'
      Params = @(
        @{ Name = 'view'; Type = 'Matrix4'; Default = $null; Desc = 'The view.' }
        @{ Name = 'projection'; Type = 'Matrix4'; Default = $null; Desc = 'The projection.' }
        @{ Name = 'currentJitter'; Type = 'Vector2'; Default = $null; Desc = 'The current jitter.' }
        @{ Name = 'prevJitter'; Type = 'Vector2'; Default = $null; Desc = 'The prev jitter.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ApplyInstance'
      Sig = 'public void ApplyInstance(Matrix4 model, Matrix4 prevModel)'
      Summary = 'Per-instance uniforms.'
      Params = @(
        @{ Name = 'model'; Type = 'Matrix4'; Default = $null; Desc = 'The model.' }
        @{ Name = 'prevModel'; Type = 'Matrix4'; Default = $null; Desc = 'The prev model.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Bind'
      Sig = 'public void Bind(CommandBuffer cmdBuffer)'
      Summary = 'Vulkan bind hook.'
      Params = @(
        @{ Name = 'cmdBuffer'; Type = 'CommandBuffer'; Default = $null; Desc = 'The cmd buffer.' }
      )
    }
    )
  }
  @{
    Id = 'materialpbr'
    TypeName = 'MaterialPBR'
    Namespace = 'Virtual3D.Draw'
    Inherits = 'Material'
    InheritsHref = 'material.html'
    Lead = 'Standard PBR material with maps and skeletal bones.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'AlbedoColor'
      Sig = 'public Vector4 AlbedoColor { get; set; }'
      Summary = 'Base color factor.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Metallic'
      Sig = 'public float Metallic { get; set; }'
      Summary = 'Metallic factor.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Roughness'
      Sig = 'public float Roughness { get; set; }'
      Summary = 'Roughness factor.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'AO'
      Sig = 'public float AO { get; set; }'
      Summary = 'Ambient occlusion factor.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'EmissiveColor'
      Sig = 'public Vector3 EmissiveColor { get; set; }'
      Summary = 'Emissive factor.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'UsePOM'
      Sig = 'public bool UsePOM { get; set; }'
      Summary = 'Parallax occlusion mapping.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'UseSelfShadows'
      Sig = 'public bool UseSelfShadows { get; set; }'
      Summary = 'Self-shadow toggle.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'AlbedoMap'
      Sig = 'public Tex2D? AlbedoMap { get; set; }'
      Summary = 'Albedo texture.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'NormalMap'
      Sig = 'public Tex2D? NormalMap { get; set; }'
      Summary = 'Normal map.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'MetallicMap'
      Sig = 'public Tex2D? MetallicMap { get; set; }'
      Summary = 'Metallic map.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'RoughnessMap'
      Sig = 'public Tex2D? RoughnessMap { get; set; }'
      Summary = 'Roughness map.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'AOMap'
      Sig = 'public Tex2D? AOMap { get; set; }'
      Summary = 'AO map.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'EmissiveMap'
      Sig = 'public Tex2D? EmissiveMap { get; set; }'
      Summary = 'Emissive map.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HeightMap'
      Sig = 'public Tex2D? HeightMap { get; set; }'
      Summary = 'Height/POM map.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'LightmapMap'
      Sig = 'public Tex2D? LightmapMap { get; set; }'
      Summary = 'Lightmap texture.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'HeightScale'
      Sig = 'public float HeightScale { get; set; }'
      Summary = 'POM height scale.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BoneMatrices'
      Sig = 'public Matrix4[]? BoneMatrices { get; set; }'
      Summary = 'Skinning matrices.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsSkeletal'
      Sig = 'public bool IsSkeletal { get; set; }'
      Summary = 'Skeletal skinning flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'DisableCulling'
      Sig = 'public bool DisableCulling { get; set; }'
      Summary = 'Disable face culling.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'EnsureEmissiveDefaults'
      Sig = 'static void EnsureEmissiveDefaults(MaterialPBR mat)'
      Summary = 'White emissive if map set.'
      Params = @(
        @{ Name = 'mat'; Type = 'MaterialPBR'; Default = $null; Desc = 'The mat.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ApplyBase'
      Sig = 'public void ApplyBase(Matrix4 view, Matrix4 projection, Vector2 currentJitter, Vector2 prevJitter)'
      Summary = 'PBR uniforms and textures.'
      Params = @(
        @{ Name = 'view'; Type = 'Matrix4'; Default = $null; Desc = 'The view.' }
        @{ Name = 'projection'; Type = 'Matrix4'; Default = $null; Desc = 'The projection.' }
        @{ Name = 'currentJitter'; Type = 'Vector2'; Default = $null; Desc = 'The current jitter.' }
        @{ Name = 'prevJitter'; Type = 'Vector2'; Default = $null; Desc = 'The prev jitter.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ApplyInstance'
      Sig = 'public void ApplyInstance(Matrix4 model, Matrix4 prevModel)'
      Summary = 'Model and bone uniforms.'
      Params = @(
        @{ Name = 'model'; Type = 'Matrix4'; Default = $null; Desc = 'The model.' }
        @{ Name = 'prevModel'; Type = 'Matrix4'; Default = $null; Desc = 'The prev model.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Apply'
      Sig = 'public void Apply(Matrix4 model, Matrix4 view, Matrix4 projection, Matrix4 prevModel)'
      Summary = 'ApplyBase plus ApplyInstance.'
      Params = @(
        @{ Name = 'model'; Type = 'Matrix4'; Default = $null; Desc = 'The model.' }
        @{ Name = 'view'; Type = 'Matrix4'; Default = $null; Desc = 'The view.' }
        @{ Name = 'projection'; Type = 'Matrix4'; Default = $null; Desc = 'The projection.' }
        @{ Name = 'prevModel'; Type = 'Matrix4'; Default = $null; Desc = 'The prev model.' }
      )
    }
    )
  }
  @{
    Id = 'scenescheduler'
    TypeName = 'SceneScheduler'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Delayed invokes, tweens, and named cooldowns.'
    Members = @(
    @{
      Kind = 'method'
      Name = 'InvokeAfter'
      Sig = 'static int InvokeAfter(float seconds, Action action)'
      Summary = 'Delayed callback; returns job id.'
      Params = @(
        @{ Name = 'seconds'; Type = 'float'; Default = $null; Desc = 'Delay or duration in seconds.' }
        @{ Name = 'action'; Type = 'Action'; Default = $null; Desc = 'Callback invoked when the timer or tween completes / fires.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Tween'
      Sig = 'static int Tween(float durationSeconds, Action<float> onStep, Action? onComplete = null, Func<float, float>? ease = null)'
      Summary = '0-1 tween; returns job id.'
      Params = @(
        @{ Name = 'durationSeconds'; Type = 'float'; Default = $null; Desc = 'Duration in seconds.' }
        @{ Name = 'onStep'; Type = 'Action<float>'; Default = $null; Desc = 'Per-frame callback receiving eased 0..1 progress.' }
        @{ Name = 'onComplete'; Type = 'Action?'; Default = 'null'; Desc = 'Optional completion callback (tween finished, or file path / null when cancelled).' }
        @{ Name = 'ease'; Type = 'Func<float, float>?'; Default = 'null'; Desc = 'Optional easing function mapping 0..1 to 0..1.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Cancel'
      Sig = 'static bool Cancel(int jobId)'
      Summary = 'Cancel delay/tween by id.'
      Params = @(
        @{ Name = 'jobId'; Type = 'int'; Default = $null; Desc = 'Scheduler job id returned by InvokeAfter / Tween.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'CancelAll'
      Sig = 'static void CancelAll()'
      Summary = 'Clear all delays/tweens.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'SetCooldown'
      Sig = 'static void SetCooldown(string name, float seconds)'
      Summary = 'Set named cooldown.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
        @{ Name = 'seconds'; Type = 'float'; Default = $null; Desc = 'Delay or duration in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'IsOnCooldown'
      Sig = 'static bool IsOnCooldown(string name)'
      Summary = 'Cooldown remaining > 0.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetCooldownRemaining'
      Sig = 'static float GetCooldownRemaining(string name)'
      Summary = 'Seconds left.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TryUseCooldown'
      Sig = 'static bool TryUseCooldown(string name, float seconds)'
      Summary = 'True if ready then start.'
      Params = @(
        @{ Name = 'name'; Type = 'string'; Default = $null; Desc = 'Object, clip, action, cooldown, or asset name.' }
        @{ Name = 'seconds'; Type = 'float'; Default = $null; Desc = 'Delay or duration in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'EaseLinear'
      Sig = 'static float EaseLinear(float t)'
      Summary = 'Linear ease.'
      Params = @(
        @{ Name = 't'; Type = 'float'; Default = $null; Desc = 'The t.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'EaseInQuad'
      Sig = 'static float EaseInQuad(float t)'
      Summary = 't squared.'
      Params = @(
        @{ Name = 't'; Type = 'float'; Default = $null; Desc = 'The t.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'EaseOutQuad'
      Sig = 'static float EaseOutQuad(float t)'
      Summary = '1-(1-t) squared.'
      Params = @(
        @{ Name = 't'; Type = 'float'; Default = $null; Desc = 'The t.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'EaseInOutQuad'
      Sig = 'static float EaseInOutQuad(float t)'
      Summary = 'In-out quad ease.'
      Params = @(
        @{ Name = 't'; Type = 'float'; Default = $null; Desc = 'The t.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Tick'
      Sig = 'static void Tick(float dt)'
      Summary = 'Advance cooldowns/delays/tweens.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    )
  }
  @{
    Id = 'debugdraw'
    TypeName = 'DebugDraw'
    Namespace = 'Virtual3D.World'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Temporary world overlay primitives for debugging.'
    Members = @(
    @{
      Kind = 'method'
      Name = 'Line'
      Sig = 'static void Line(Vector3 from, Vector3 to, Vector4? color = null, float duration = 0)'
      Summary = 'Draw line.'
      Params = @(
        @{ Name = 'from'; Type = 'Vector3'; Default = $null; Desc = 'Segment / ray start.' }
        @{ Name = 'to'; Type = 'Vector3'; Default = $null; Desc = 'Segment end.' }
        @{ Name = 'color'; Type = 'Vector4?'; Default = 'null'; Desc = 'RGBA color; null uses DebugDraw default.' }
        @{ Name = 'duration'; Type = 'float'; Default = '0'; Desc = 'Duration in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Ray'
      Sig = 'static void Ray(Vector3 origin, Vector3 direction, float length, Vector4? color = null, float duration = 0)'
      Summary = 'Draw ray.'
      Params = @(
        @{ Name = 'origin'; Type = 'Vector3'; Default = $null; Desc = 'Ray or probe origin.' }
        @{ Name = 'direction'; Type = 'Vector3'; Default = $null; Desc = 'Direction vector (normalized when used as a facing).' }
        @{ Name = 'length'; Type = 'float'; Default = $null; Desc = 'Ray draw length.' }
        @{ Name = 'color'; Type = 'Vector4?'; Default = 'null'; Desc = 'RGBA color; null uses DebugDraw default.' }
        @{ Name = 'duration'; Type = 'float'; Default = '0'; Desc = 'Duration in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Sphere'
      Sig = 'static void Sphere(Vector3 center, float radius, Vector4? color = null, float duration = 0)'
      Summary = 'Draw sphere.'
      Params = @(
        @{ Name = 'center'; Type = 'Vector3'; Default = $null; Desc = 'World-space center.' }
        @{ Name = 'radius'; Type = 'float'; Default = $null; Desc = 'Sphere or search radius.' }
        @{ Name = 'color'; Type = 'Vector4?'; Default = 'null'; Desc = 'RGBA color; null uses DebugDraw default.' }
        @{ Name = 'duration'; Type = 'float'; Default = '0'; Desc = 'Duration in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Box'
      Sig = 'static void Box(Vector3 center, Vector3 halfExtents, Vector4? color = null, float duration = 0)'
      Summary = 'Draw box.'
      Params = @(
        @{ Name = 'center'; Type = 'Vector3'; Default = $null; Desc = 'World-space center.' }
        @{ Name = 'halfExtents'; Type = 'Vector3'; Default = $null; Desc = 'Axis-aligned box half-size.' }
        @{ Name = 'color'; Type = 'Vector4?'; Default = 'null'; Desc = 'RGBA color; null uses DebugDraw default.' }
        @{ Name = 'duration'; Type = 'float'; Default = '0'; Desc = 'Duration in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Axes'
      Sig = 'static void Axes(Vector3 origin, float size = 1, float duration = 0)'
      Summary = 'Draw XYZ axes.'
      Params = @(
        @{ Name = 'origin'; Type = 'Vector3'; Default = $null; Desc = 'Ray or probe origin.' }
        @{ Name = 'size'; Type = 'float'; Default = '1'; Desc = 'Primitive size (edge length or plane extent).' }
        @{ Name = 'duration'; Type = 'float'; Default = '0'; Desc = 'Duration in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Clear'
      Sig = 'static void Clear()'
      Summary = 'Clear all prims.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Tick'
      Sig = 'static void Tick(float dt)'
      Summary = 'Age duration>0 prims.'
      Params = @(
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'EndFrame'
      Sig = 'static void EndFrame()'
      Summary = 'Remove one-frame prims.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'RenderOverlay'
      Sig = 'static void RenderOverlay(Draw2D renderer, CameraComponent? camera, Vector2 viewportSize)'
      Summary = 'Project and draw overlay.'
      Params = @(
        @{ Name = 'renderer'; Type = 'Draw2D'; Default = $null; Desc = 'Draw2D or game renderer used for the call.' }
        @{ Name = 'camera'; Type = 'CameraComponent?'; Default = $null; Desc = 'CameraComponent to bind as ActiveCamera.' }
        @{ Name = 'viewportSize'; Type = 'Vector2'; Default = $null; Desc = 'The viewport size.' }
      )
    }
    )
  }
  @{
    Id = 'gamemaths'
    TypeName = 'GameMaths'
    Namespace = 'Virtual3D.Core'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Remap, damp, angles, and intersection helpers.'
    Members = @(
    @{
      Kind = 'method'
      Name = 'DistanceToLineSegment'
      Sig = 'static float DistanceToLineSegment(Vector2 p, Vector2 a, Vector2 b)'
      Summary = '2D point to segment distance.'
      Params = @(
        @{ Name = 'p'; Type = 'Vector2'; Default = $null; Desc = 'The p.' }
        @{ Name = 'a'; Type = 'Vector2'; Default = $null; Desc = 'The a.' }
        @{ Name = 'b'; Type = 'Vector2'; Default = $null; Desc = 'The b.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'PointInRotatedRect'
      Sig = 'static bool PointInRotatedRect(Vector2 p, Vector2 rectCenter, Vector2 rectSize, float rectRotation)'
      Summary = 'Rotated AABB hit-test.'
      Params = @(
        @{ Name = 'p'; Type = 'Vector2'; Default = $null; Desc = 'The p.' }
        @{ Name = 'rectCenter'; Type = 'Vector2'; Default = $null; Desc = 'The rect center.' }
        @{ Name = 'rectSize'; Type = 'Vector2'; Default = $null; Desc = 'The rect size.' }
        @{ Name = 'rectRotation'; Type = 'float'; Default = $null; Desc = 'The rect rotation.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RotateVec2'
      Sig = 'static Vector2 RotateVec2(Vector2 vec, float rotation)'
      Summary = '2D rotate by radians.'
      Params = @(
        @{ Name = 'vec'; Type = 'Vector2'; Default = $null; Desc = 'The vec.' }
        @{ Name = 'rotation'; Type = 'float'; Default = $null; Desc = 'The rotation.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayTriangleIntersect'
      Sig = 'static bool RayTriangleIntersect(Vector3 orig, Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2, out float t)'
      Summary = 'Single-sided ray/triangle.'
      Params = @(
        @{ Name = 'orig'; Type = 'Vector3'; Default = $null; Desc = 'The orig.' }
        @{ Name = 'dir'; Type = 'Vector3'; Default = $null; Desc = 'The dir.' }
        @{ Name = 'v0'; Type = 'Vector3'; Default = $null; Desc = 'The v0.' }
        @{ Name = 'v1'; Type = 'Vector3'; Default = $null; Desc = 'The v1.' }
        @{ Name = 'v2'; Type = 'Vector3'; Default = $null; Desc = 'The v2.' }
        @{ Name = 't'; Type = 'out float'; Default = $null; Desc = 'The t.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayTriangleIntersectDoubleSided'
      Sig = 'static bool RayTriangleIntersectDoubleSided(Vector3 orig, Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2, out float t)'
      Summary = 'Double-sided triangle hit.'
      Params = @(
        @{ Name = 'orig'; Type = 'Vector3'; Default = $null; Desc = 'The orig.' }
        @{ Name = 'dir'; Type = 'Vector3'; Default = $null; Desc = 'The dir.' }
        @{ Name = 'v0'; Type = 'Vector3'; Default = $null; Desc = 'The v0.' }
        @{ Name = 'v1'; Type = 'Vector3'; Default = $null; Desc = 'The v1.' }
        @{ Name = 'v2'; Type = 'Vector3'; Default = $null; Desc = 'The v2.' }
        @{ Name = 't'; Type = 'out float'; Default = $null; Desc = 'The t.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RayAABBIntersect'
      Sig = 'static bool RayAABBIntersect(Vector3 orig, Vector3 dir, BoundingBox aabb, out float tMin)'
      Summary = 'Ray vs AABB.'
      Params = @(
        @{ Name = 'orig'; Type = 'Vector3'; Default = $null; Desc = 'The orig.' }
        @{ Name = 'dir'; Type = 'Vector3'; Default = $null; Desc = 'The dir.' }
        @{ Name = 'aabb'; Type = 'BoundingBox'; Default = $null; Desc = 'The aabb.' }
        @{ Name = 'tMin'; Type = 'out float'; Default = $null; Desc = 'The t min.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Remap'
      Sig = 'static float Remap(float value, float inMin, float inMax, float outMin, float outMax)'
      Summary = 'Linear remap.'
      Params = @(
        @{ Name = 'value'; Type = 'float'; Default = $null; Desc = 'Input value to remap or ease.' }
        @{ Name = 'inMin'; Type = 'float'; Default = $null; Desc = 'Input range minimum.' }
        @{ Name = 'inMax'; Type = 'float'; Default = $null; Desc = 'Input range maximum.' }
        @{ Name = 'outMin'; Type = 'float'; Default = $null; Desc = 'Output range minimum.' }
        @{ Name = 'outMax'; Type = 'float'; Default = $null; Desc = 'Output range maximum.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RemapClamped'
      Sig = 'static float RemapClamped(float value, float inMin, float inMax, float outMin, float outMax)'
      Summary = 'Remap with clamped input.'
      Params = @(
        @{ Name = 'value'; Type = 'float'; Default = $null; Desc = 'Input value to remap or ease.' }
        @{ Name = 'inMin'; Type = 'float'; Default = $null; Desc = 'Input range minimum.' }
        @{ Name = 'inMax'; Type = 'float'; Default = $null; Desc = 'Input range maximum.' }
        @{ Name = 'outMin'; Type = 'float'; Default = $null; Desc = 'Output range minimum.' }
        @{ Name = 'outMax'; Type = 'float'; Default = $null; Desc = 'Output range maximum.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SmoothStep'
      Sig = 'static float SmoothStep(float edge0, float edge1, float x)'
      Summary = 'Hermite smoothstep.'
      Params = @(
        @{ Name = 'edge0'; Type = 'float'; Default = $null; Desc = 'The edge0.' }
        @{ Name = 'edge1'; Type = 'float'; Default = $null; Desc = 'The edge1.' }
        @{ Name = 'x'; Type = 'float'; Default = $null; Desc = 'The x.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Damp'
      Sig = 'static float Damp(float current, float target, float smoothing, float dt)'
      Summary = 'Exp damp scalar.'
      Params = @(
        @{ Name = 'current'; Type = 'float'; Default = $null; Desc = 'Current value before damping.' }
        @{ Name = 'target'; Type = 'float'; Default = $null; Desc = 'Target GraphNode / actor.' }
        @{ Name = 'smoothing'; Type = 'float'; Default = $null; Desc = 'Exponential damp factor; higher settles faster.' }
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Damp'
      Sig = 'static Vector3 Damp(Vector3 current, Vector3 target, float smoothing, float dt)'
      Summary = 'Exp damp vector.'
      Params = @(
        @{ Name = 'current'; Type = 'Vector3'; Default = $null; Desc = 'Current value before damping.' }
        @{ Name = 'target'; Type = 'Vector3'; Default = $null; Desc = 'Target GraphNode / actor.' }
        @{ Name = 'smoothing'; Type = 'float'; Default = $null; Desc = 'Exponential damp factor; higher settles faster.' }
        @{ Name = 'dt'; Type = 'float'; Default = $null; Desc = 'Frame delta time in seconds.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'LerpAngle'
      Sig = 'static float LerpAngle(float fromRadians, float toRadians, float t)'
      Summary = 'Shortest-path angle lerp.'
      Params = @(
        @{ Name = 'fromRadians'; Type = 'float'; Default = $null; Desc = 'The from radians.' }
        @{ Name = 'toRadians'; Type = 'float'; Default = $null; Desc = 'The to radians.' }
        @{ Name = 't'; Type = 'float'; Default = $null; Desc = 'The t.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'DeltaAngle'
      Sig = 'static float DeltaAngle(float fromRadians, float toRadians)'
      Summary = 'Signed angle delta.'
      Params = @(
        @{ Name = 'fromRadians'; Type = 'float'; Default = $null; Desc = 'The from radians.' }
        @{ Name = 'toRadians'; Type = 'float'; Default = $null; Desc = 'The to radians.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AngleBetween'
      Sig = 'static float AngleBetween(Vector3 a, Vector3 b)'
      Summary = 'Unsigned angle between vectors.'
      Params = @(
        @{ Name = 'a'; Type = 'Vector3'; Default = $null; Desc = 'The a.' }
        @{ Name = 'b'; Type = 'Vector3'; Default = $null; Desc = 'The b.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SignedAngle'
      Sig = 'static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)'
      Summary = 'Signed angle about axis.'
      Params = @(
        @{ Name = 'from'; Type = 'Vector3'; Default = $null; Desc = 'Segment / ray start.' }
        @{ Name = 'to'; Type = 'Vector3'; Default = $null; Desc = 'Segment end.' }
        @{ Name = 'axis'; Type = 'Vector3'; Default = $null; Desc = 'The axis.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ClosestPointOnAABB'
      Sig = 'static Vector3 ClosestPointOnAABB(Vector3 point, BoundingBox aabb)'
      Summary = 'Closest point on box.'
      Params = @(
        @{ Name = 'point'; Type = 'Vector3'; Default = $null; Desc = 'The point.' }
        @{ Name = 'aabb'; Type = 'BoundingBox'; Default = $null; Desc = 'The aabb.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'DistanceToAABB'
      Sig = 'static float DistanceToAABB(Vector3 point, BoundingBox aabb)'
      Summary = 'Distance to box.'
      Params = @(
        @{ Name = 'point'; Type = 'Vector3'; Default = $null; Desc = 'The point.' }
        @{ Name = 'aabb'; Type = 'BoundingBox'; Default = $null; Desc = 'The aabb.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'SphereOverlapsAABB'
      Sig = 'static bool SphereOverlapsAABB(Vector3 center, float radius, BoundingBox aabb)'
      Summary = 'Sphere/AABB overlap.'
      Params = @(
        @{ Name = 'center'; Type = 'Vector3'; Default = $null; Desc = 'World-space center.' }
        @{ Name = 'radius'; Type = 'float'; Default = $null; Desc = 'Sphere or search radius.' }
        @{ Name = 'aabb'; Type = 'BoundingBox'; Default = $null; Desc = 'The aabb.' }
      )
    }
    )
  }
  @{
    Id = 'gamerandom'
    TypeName = 'GameRandom'
    Namespace = 'Virtual3D.Core'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Seeded gameplay random helpers.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Value'
      Sig = 'static float Value { get; }'
      Summary = 'NextSingle [0,1).'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Range'
      Sig = 'static float Range(float minInclusive, float maxInclusive)'
      Summary = 'Float inclusive range.'
      Params = @(
        @{ Name = 'minInclusive'; Type = 'float'; Default = $null; Desc = 'The min inclusive.' }
        @{ Name = 'maxInclusive'; Type = 'float'; Default = $null; Desc = 'The max inclusive.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Range'
      Sig = 'static int Range(int minInclusive, int maxExclusive)'
      Summary = 'Int range (max exclusive).'
      Params = @(
        @{ Name = 'minInclusive'; Type = 'int'; Default = $null; Desc = 'The min inclusive.' }
        @{ Name = 'maxExclusive'; Type = 'int'; Default = $null; Desc = 'The max exclusive.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Chance'
      Sig = 'static bool Chance(float probability01)'
      Summary = 'Bernoulli trial.'
      Params = @(
        @{ Name = 'probability01'; Type = 'float'; Default = $null; Desc = 'Probability in [0,1].' }
      )
    }
    @{
      Kind = 'method'
      Name = 'InsideUnitSphere'
      Sig = 'static Vector3 InsideUnitSphere()'
      Summary = 'Uniform in unit ball.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'OnUnitSphere'
      Sig = 'static Vector3 OnUnitSphere()'
      Summary = 'Unit sphere surface.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'InsideUnitCircle'
      Sig = 'static Vector2 InsideUnitCircle()'
      Summary = 'Uniform in unit disk.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'InsideBox'
      Sig = 'static Vector3 InsideBox(Vector3 halfExtents)'
      Summary = 'Uniform in AABB about origin.'
      Params = @(
        @{ Name = 'halfExtents'; Type = 'Vector3'; Default = $null; Desc = 'Axis-aligned box half-size.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'DirectionInCone'
      Sig = 'static Vector3 DirectionInCone(Vector3 axis, float halfAngleRadians)'
      Summary = 'Random unit dir in cone.'
      Params = @(
        @{ Name = 'axis'; Type = 'Vector3'; Default = $null; Desc = 'The axis.' }
        @{ Name = 'halfAngleRadians'; Type = 'float'; Default = $null; Desc = 'Cone half-angle in radians.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Shuffle'
      Sig = 'static void Shuffle<T>(IList<T> list)'
      Summary = 'Fisher-Yates shuffle.'
      Params = @(
        @{ Name = 'list'; Type = 'IList<T>'; Default = $null; Desc = 'In-place shuffle target.' }
      )
    }
    )
  }
  @{
    Id = 'showineditorattribute'
    TypeName = 'ShowInEditorAttribute'
    Namespace = 'Virtual3D.UI'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Expose a property in the inspector.'
    Members = @(
    @{
      Kind = 'ctor'
      Name = 'ShowInEditorAttribute'
      Sig = 'public ShowInEditorAttribute()'
      Summary = 'Mark property shown in editor.'
      Params = @()
    }
    )
  }
  @{
    Id = 'userpropertyattribute'
    TypeName = 'UserPropertyAttribute'
    Namespace = 'Virtual3D.UI'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Mark a property as user-facing.'
    Members = @(
    @{
      Kind = 'ctor'
      Name = 'UserPropertyAttribute'
      Sig = 'public UserPropertyAttribute()'
      Summary = 'Mark as user-facing property.'
      Params = @()
    }
    )
  }
  @{
    Id = 'hideineditorattribute'
    TypeName = 'HideInEditorAttribute'
    Namespace = 'Virtual3D.UI'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Hide a property from the inspector.'
    Members = @(
    @{
      Kind = 'ctor'
      Name = 'HideInEditorAttribute'
      Sig = 'public HideInEditorAttribute()'
      Summary = 'Mark property hidden in editor.'
      Params = @()
    }
    )
  }
  @{
    Id = 'rangeattribute'
    TypeName = 'RangeAttribute'
    Namespace = 'Virtual3D.UI'
    Inherits = $null
    InheritsHref = $null
    Lead = 'Numeric min/max range for editor widgets.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'Min'
      Sig = 'public float Min { get; }'
      Summary = 'Range minimum.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Max'
      Sig = 'public float Max { get; }'
      Summary = 'Range maximum.'
      Params = @()
    }
    @{
      Kind = 'ctor'
      Name = 'RangeAttribute'
      Sig = 'public RangeAttribute(float min, float max)'
      Summary = 'Ctor stores min/max.'
      Params = @(
        @{ Name = 'min'; Type = 'float'; Default = $null; Desc = 'Inclusive lower bound.' }
        @{ Name = 'max'; Type = 'float'; Default = $null; Desc = 'Inclusive upper bound.' }
      )
    }
    )
  }
  @{
    Id = 'ieditorwindow'
    TypeName = 'IEditorWindow'
    Namespace = 'Virtual3D.UI'
    Inherits = 'IWindow'
    InheritsHref = 'iwindow.html'
    Lead = 'Editor plugin window base (concrete class; I prefix is historical).'
    Members = @(
    @{
      Kind = 'property'
      Name = 'MenuPath'
      Sig = 'public string MenuPath { get; }'
      Summary = 'Editor menu path.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Singleton'
      Sig = 'public bool Singleton { get; set; }'
      Summary = 'Reuse one instance (default true).'
      Params = @()
    }
    @{
      Kind = 'ctor'
      Name = 'IEditorWindow'
      Sig = 'public IEditorWindow()'
      Summary = 'Calls InitEditorWindow.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'Open'
      Sig = 'static IEditorWindow Open(Type pluginType)'
      Summary = 'Show/create plugin window.'
      Params = @(
        @{ Name = 'pluginType'; Type = 'Type'; Default = $null; Desc = 'Concrete IEditorWindow subclass Type.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'ClearSingletons'
      Sig = 'static void ClearSingletons()'
      Summary = 'Hide and clear singleton map.'
      Params = @()
    }
    @{
      Kind = 'protected'
      Name = 'SetMenuName'
      Sig = 'protected protected void SetMenuName(string menuPath)'
      Summary = 'Set MenuPath from subclass InitEditorWindow.'
      Params = @(
        @{ Name = 'menuPath'; Type = 'string'; Default = $null; Desc = 'Main-menu path for IEditorWindow registration.' }
      )
    }
    @{
      Kind = 'protected'
      Name = 'InitEditorWindow'
      Sig = 'protected protected virtual void InitEditorWindow()'
      Summary = 'Override to configure menu path and chrome.'
      Params = @()
    }
    )
  }
  @{
    Id = 'iwindow'
    TypeName = 'IWindow'
    Namespace = 'Virtual3D.UI'
    Inherits = 'UIControl'
    InheritsHref = $null
    Lead = 'Tool window chrome, docking, and content root for editor and game UI.'
    Members = @(
    @{
      Kind = 'property'
      Name = 'DefaultSize'
      Sig = 'public Vector2 DefaultSize { get; }'
      Summary = 'Default (400, 300).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Title'
      Sig = 'public string Title { get; set; }'
      Summary = 'Window title.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsDraggable'
      Sig = 'public bool IsDraggable { get; set; }'
      Summary = 'Title-bar drag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsResizable'
      Sig = 'public bool IsResizable { get; set; }'
      Summary = 'Edge resize enabled.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ShowTitleBar'
      Sig = 'public bool ShowTitleBar { get; set; }'
      Summary = 'Title bar visibility.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'TitleBarHeight'
      Sig = 'public float TitleBarHeight { get; set; }'
      Summary = 'Title bar height (30).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'Icon'
      Sig = 'public Tex2D? Icon { get; set; }'
      Summary = 'Title-bar icon.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'DragsOSWindow'
      Sig = 'public bool DragsOSWindow { get; set; }'
      Summary = 'Drag moves OS host.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'CanBeOSWindow'
      Sig = 'public bool CanBeOSWindow { get; set; }'
      Summary = 'Allowed to float as OS window.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'NoDockingAllowed'
      Sig = 'public bool NoDockingAllowed { get; set; }'
      Summary = 'Disable dock/tab merge.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'NoResizing'
      Sig = 'public bool NoResizing { get; set; }'
      Summary = 'Disable edge grips.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'StayOnTop'
      Sig = 'public bool StayOnTop { get; set; }'
      Summary = 'OS floating stay-on-top.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'SmartResize'
      Sig = 'public bool SmartResize { get; set; }'
      Summary = 'One-shot smart size on undock.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsResizing'
      Sig = 'public bool IsResizing { get; }'
      Summary = 'Currently resizing.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ShowCloseButton'
      Sig = 'public bool ShowCloseButton { get; set; }'
      Summary = 'Close chrome button.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ShowMaximizeButton'
      Sig = 'public bool ShowMaximizeButton { get; set; }'
      Summary = 'Maximize chrome button.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ShowMinimizeButton'
      Sig = 'public bool ShowMinimizeButton { get; set; }'
      Summary = 'Minimize chrome button.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ShowShadow'
      Sig = 'public bool ShowShadow { get; set; }'
      Summary = 'Draw drop shadow.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'GlassTitleBar'
      Sig = 'public bool GlassTitleBar { get; set; }'
      Summary = 'Glass title style flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'GlassContent'
      Sig = 'public bool GlassContent { get; set; }'
      Summary = 'Glass content style flag.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FooterHeight'
      Sig = 'public float FooterHeight { get; set; }'
      Summary = 'Reserved footer height.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'EnableScrollbar'
      Sig = 'public bool EnableScrollbar { get; set; }'
      Summary = 'ScrollContainer.AllowScrolling.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'DisableScrollbar'
      Sig = 'public bool DisableScrollbar { get; set; }'
      Summary = 'ForceDisableScrollbar.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BackgroundColorTop'
      Sig = 'public Vector4 BackgroundColorTop { get; set; }'
      Summary = 'BG gradient top.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BackgroundColorBottom'
      Sig = 'public Vector4 BackgroundColorBottom { get; set; }'
      Summary = 'BG gradient bottom.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BackgroundColor'
      Sig = 'public Vector4 BackgroundColor { get; set; }'
      Summary = 'Sets top/bottom from solid.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'TitleBarColorTop'
      Sig = 'public Vector4 TitleBarColorTop { get; set; }'
      Summary = 'Title gradient top.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'TitleBarColorBottom'
      Sig = 'public Vector4 TitleBarColorBottom { get; set; }'
      Summary = 'Title gradient bottom.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'TitleBarColor'
      Sig = 'public Vector4 TitleBarColor { get; set; }'
      Summary = 'Sets title gradient from solid.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'BorderColor'
      Sig = 'public Vector4 BorderColor { get; set; }'
      Summary = 'Window border color.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'OnClose'
      Sig = 'public Action? OnClose { get; set; }'
      Summary = 'Close callback.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'MainMenu'
      Sig = 'public IMainMenu? MainMenu { get; set; }'
      Summary = 'Optional main menu chrome.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ToolBar'
      Sig = 'public IToolBar? ToolBar { get; set; }'
      Summary = 'Optional toolbar chrome.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'PersistInLayout'
      Sig = 'public bool PersistInLayout { get; }'
      Summary = 'Include in dock layout save.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'LayoutRestorePath'
      Sig = 'public string? LayoutRestorePath { get; }'
      Summary = 'Document restore path.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'DockedEntries'
      Sig = 'public List<IWindow> DockedEntries { get; }'
      Summary = 'Tab-docked guest windows.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'ActiveDockIndex'
      Sig = 'public int ActiveDockIndex { get; set; }'
      Summary = 'Active tab (-1 = host).'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsDockedGuest'
      Sig = 'public bool IsDockedGuest { get; }'
      Summary = 'Parent is IWindow.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsDocked'
      Sig = 'public bool IsDocked { get; }'
      Summary = 'In dock/splitter/tab group.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsExternalFloating'
      Sig = 'public bool IsExternalFloating { get; }'
      Summary = 'Hosted in OS floating window.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'IsTabbed'
      Sig = 'public bool IsTabbed { get; set; }'
      Summary = 'Tabbed guest state.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'SizeExcludesTitleBar'
      Sig = 'public bool SizeExcludesTitleBar { get; set; }'
      Summary = 'Content-only size while docked.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'TabHeight'
      Sig = 'public float TabHeight { get; }'
      Summary = 'Tab strip height (30).'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetActiveResizeEdges'
      Sig = 'public WindowResizeEdges GetActiveResizeEdges()'
      Summary = 'Active resize edges or None.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'ApplyExternalFloatingSize'
      Sig = 'public void ApplyExternalFloatingSize()'
      Summary = 'Add title bar into Size.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetExternalFloatingSize'
      Sig = 'public Vector2 GetExternalFloatingSize()'
      Summary = 'OS client size.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetSmartContentSize'
      Sig = 'public Vector2? GetSmartContentSize()'
      Summary = 'Optional smart undock size.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'PrepareForDocsCapture'
      Sig = 'public void PrepareForDocsCapture(float maxHeight = 1400)'
      Summary = 'Expand for screenshots.'
      Params = @(
        @{ Name = 'maxHeight'; Type = 'float'; Default = '1400'; Desc = 'Optional; defaults to 1400.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'GetResizeEdgesAt'
      Sig = 'public WindowResizeEdges GetResizeEdgesAt(Vector2 localMouse)'
      Summary = 'Hit-test grips.'
      Params = @(
        @{ Name = 'localMouse'; Type = 'Vector2'; Default = $null; Desc = 'The local mouse.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'RebuildTitle'
      Sig = 'public void RebuildTitle()'
      Summary = 'Title from host/active tab.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'GetContentOffset'
      Sig = 'public float GetContentOffset()'
      Summary = 'Y offset below chrome.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'AddChild'
      Sig = 'public void AddChild(GameObject child, bool preserveWorldTransform = false)'
      Summary = 'Non-internal children go to content root.'
      Params = @(
        @{ Name = 'child'; Type = 'GameObject'; Default = $null; Desc = 'Child object to reparent or remove.' }
        @{ Name = 'preserveWorldTransform'; Type = 'bool'; Default = 'false'; Desc = 'When true, keep world transform after reparent.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddChild'
      Sig = 'public void AddChild(UIControl child)'
      Summary = 'Add UI child.'
      Params = @(
        @{ Name = 'child'; Type = 'UIControl'; Default = $null; Desc = 'Child object to reparent or remove.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'Dock'
      Sig = 'public void Dock(IWindow win)'
      Summary = 'Tab-merge window.'
      Params = @(
        @{ Name = 'win'; Type = 'IWindow'; Default = $null; Desc = 'The win.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'AddDocked'
      Sig = 'public void AddDocked(IWindow window)'
      Summary = 'Alias Dock.'
      Params = @(
        @{ Name = 'window'; Type = 'IWindow'; Default = $null; Desc = 'The window.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'UndockFromDockSystem'
      Sig = 'public void UndockFromDockSystem()'
      Summary = 'Pull out of WindowDockManager.'
      Params = @()
    }
    @{
      Kind = 'method'
      Name = 'UndockTab'
      Sig = 'public void UndockTab(int index)'
      Summary = 'Undock guest or host.'
      Params = @(
        @{ Name = 'index'; Type = 'int'; Default = $null; Desc = 'The index.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'StartDraggingExternal'
      Sig = 'public void StartDraggingExternal(Vector2 dragOffset)'
      Summary = 'Begin external drag.'
      Params = @(
        @{ Name = 'dragOffset'; Type = 'Vector2'; Default = $null; Desc = 'The drag offset.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'TryDropOnTarget'
      Sig = 'public void TryDropOnTarget()'
      Summary = 'Drop into dock or tab bar.'
      Params = @()
    }
    @{
      Kind = 'protected'
      Name = 'CreateSplitLayout'
      Sig = 'protected protected SplitLayout CreateSplitLayout(...)'
      Summary = 'Protected helper: sidebar/main/status split layout.'
      Params = @()
    }
    @{
      Kind = 'protected'
      Name = 'AddLabeledSlider'
      Sig = 'protected protected SliderRow AddLabeledSlider(...)'
      Summary = 'Protected helper: slider plus value label row.'
      Params = @()
    }
    )
  }
  @{
    Id = 'dialogs'
    TypeName = 'Dialogs'
    Namespace = 'Virtual3D.UI'
    Inherits = $null
    InheritsHref = $null
    Lead = 'FileBrowser, FolderBrowser, and IMessageBox show APIs.'
    Members = @(
    @{
      Kind = 'method'
      Name = 'IMessageBox.Show'
      Sig = 'static IMessageBox Show(GameUI ui, string title, string message)'
      Summary = 'Add centered message box to UI.'
      Params = @(
        @{ Name = 'ui'; Type = 'GameUI'; Default = $null; Desc = 'GameUI that hosts the floating dialog.' }
        @{ Name = 'title'; Type = 'string'; Default = $null; Desc = 'Window or dialog title.' }
        @{ Name = 'message'; Type = 'string'; Default = $null; Desc = 'Body text for the message box.' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FileBrowser.Show'
      Sig = 'static void Show(GameUI ui, Action<string?> onComplete)'
      Summary = 'Open file picker with defaults.'
      Params = @(
        @{ Name = 'ui'; Type = 'GameUI'; Default = $null; Desc = 'GameUI that hosts the floating dialog.' }
        @{ Name = 'onComplete'; Type = 'Action<string?>'; Default = $null; Desc = 'Optional completion callback (tween finished, or file path / null when cancelled).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FileBrowser.Show'
      Sig = 'static void Show(GameUI ui, FileBrowserOptions? options, Action<string?> onComplete)'
      Summary = 'Open file picker; callback path or null.'
      Params = @(
        @{ Name = 'ui'; Type = 'GameUI'; Default = $null; Desc = 'GameUI that hosts the floating dialog.' }
        @{ Name = 'options'; Type = 'FileBrowserOptions?'; Default = $null; Desc = 'Browser options (title, filter, MemoryKey, initial path).' }
        @{ Name = 'onComplete'; Type = 'Action<string?>'; Default = $null; Desc = 'Optional completion callback (tween finished, or file path / null when cancelled).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FolderBrowser.Show'
      Sig = 'static void Show(GameUI ui, Action<string?> onComplete)'
      Summary = 'Open folder picker with defaults.'
      Params = @(
        @{ Name = 'ui'; Type = 'GameUI'; Default = $null; Desc = 'GameUI that hosts the floating dialog.' }
        @{ Name = 'onComplete'; Type = 'Action<string?>'; Default = $null; Desc = 'Optional completion callback (tween finished, or file path / null when cancelled).' }
      )
    }
    @{
      Kind = 'method'
      Name = 'FolderBrowser.Show'
      Sig = 'static void Show(GameUI ui, FolderBrowserOptions? options, Action<string?> onComplete)'
      Summary = 'Open folder picker; callback path or null.'
      Params = @(
        @{ Name = 'ui'; Type = 'GameUI'; Default = $null; Desc = 'GameUI that hosts the floating dialog.' }
        @{ Name = 'options'; Type = 'FolderBrowserOptions?'; Default = $null; Desc = 'Browser options (title, filter, MemoryKey, initial path).' }
        @{ Name = 'onComplete'; Type = 'Action<string?>'; Default = $null; Desc = 'Optional completion callback (tween finished, or file path / null when cancelled).' }
      )
    }
    @{
      Kind = 'enum'
      Name = 'FileBrowserMode'
      Sig = 'public Open, Save'
      Summary = 'Open, Save'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FileBrowserOptions.Title'
      Sig = 'public string Title { get; set; }'
      Summary = 'Dialog title.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FileBrowserOptions.Mode'
      Sig = 'public FileBrowserMode Mode { get; set; }'
      Summary = 'Open or Save.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FileBrowserOptions.Filter'
      Sig = 'public string Filter { get; set; }'
      Summary = 'e.g. *.scene;*.txt.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FolderBrowserOptions.Title'
      Sig = 'public string Title { get; set; }'
      Summary = 'Dialog title.'
      Params = @()
    }
    @{
      Kind = 'property'
      Name = 'FolderBrowserOptions.RequireProjectInfo'
      Sig = 'public bool RequireProjectInfo { get; set; }'
      Summary = 'Require project.info.'
      Params = @()
    }
    )
  }
)
