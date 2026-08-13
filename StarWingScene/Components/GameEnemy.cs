using System;
using System.ComponentModel;
using OpenTK.Mathematics;
using Virtual3D.Core;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Damageable enemy base. When <see cref="HP"/> reaches zero, plays
/// <see cref="DeadFXPath"/> at the node center and despawns.
/// </summary>
public class GameEnemy : GameNode
{
    private bool _dead;

    public GameEnemy()
    {
        Name = "Enemy";
    }

    [ShowInEditor]
    [Category("Enemy")]
    [Description("Hit points. Reaches zero → death FX + despawn.")]
    public float HP { get; set; } = 1.0f;

    [ShowInEditor]
    [Category("Enemy")]
    [Description("One-shot FX played at this node's center when HP hits zero.")]
    public string DeadFXPath { get; set; } = "assets/explosion.particlefx.json";

    /// <summary>True after <see cref="Hit"/> has triggered death.</summary>
    [Browsable(false)]
    public bool IsDead => _dead;

    /// <summary>
    /// Apply damage. When HP drops to zero or below, plays the dead FX and despawns.
    /// </summary>
    public virtual void Hit(float damage)
    {
        if (_dead || ProjectInfo.CurrentRunMode != RunMode.Playing)
            return;

        float dmg = Math.Max(0f, damage);
        if (dmg <= 0f)
            return;

        HP -= dmg;
        if (HP > 0f)
            return;

        HP = 0f;
        Die();
    }

    /// <summary>Play death FX at world center, then remove from the scene.</summary>
    protected virtual void Die()
    {
        if (_dead)
            return;
        _dead = true;

        Vector3 center = WorldPosition;
        string fxPath = DeadFXPath;
        var graph = Graph;

        // CurrentScene.Destroy does not run Stop/OnDestroy — drop lock/radar now.
        GameHud.UnregisterTrackable(this);

        CurrentScene.Destroy(this);
        if (graph != null)
            graph.StructureDirty = true;

        if (!string.IsNullOrWhiteSpace(fxPath))
            CurrentScene.PlayFX(fxPath, center, autoBegin: true);
    }
}
