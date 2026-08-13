using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using Virtual3D.Core;
using Virtual3D.States;
using Virtual3D.UI;
using Virtual3D.World;

// Tutorial 22 - Capstone OrbArenaState
// Owns score / time / phase. No SetVisual: parent LoadV3d PrimaryNode under spawned Orb.
// Restart is BeginRound teardown + init (not RequestRestart).

public enum ArenaPhase { Playing, Won, Lost }

public class OrbArenaState : State
{
    private const int TargetScore = 8;

    private int _score;
    private float _timeLeft = 60f;
    private float _respawnTimer = -1f;
    private ArenaPhase _phase;
    private TextLabel? _scoreLabel;
    private TextLabel? _timeLabel;
    private TextLabel? _resultLabel;
    private ArenaPlayer? _player;
    private readonly List<GraphNode> _orbSpawns = new();
    private readonly List<GraphNode> _hazardSpawns = new();
    private readonly List<GraphNode> _runtimeActors = new();

    public override void InitState()
    {
        base.InitState();
        LoadHud();
        CacheSpawns();
        BeginRound();
    }

    private void LoadHud()
    {
        var hud = ResourceManager.LoadUI(
            "ui/orb-arena.ui",
            new Vector2(Window.ClientSize.X, Window.ClientSize.Y));
        UI.AddCollection(hud);
        _scoreLabel = hud.FindControl<TextLabel>("Score Label");
        _timeLabel = hud.FindControl<TextLabel>("Time Label");
        _resultLabel = hud.FindControl<TextLabel>("Result Label");
    }

    private void CacheSpawns()
    {
        _orbSpawns.Clear();
        _hazardSpawns.Clear();
        _orbSpawns.AddRange(CurrentScene.FindNodesWithTag("orb-spawn"));
        _hazardSpawns.AddRange(CurrentScene.FindNodesWithTag("hazard-spawn"));
        _player = CurrentScene.FindNearest<ArenaPlayer>(Vector3.Zero, float.MaxValue);
    }

    private void BeginRound()
    {
        _score = 0;
        _timeLeft = 60f;
        _respawnTimer = -1f;
        _phase = ArenaPhase.Playing;
        ResetPlayer();
        DestroyRuntimeActors();
        SpawnNextOrb();
        SpawnHazards();
        RefreshHud();
        if (_resultLabel != null)
            _resultLabel.Text = "";
    }

    private void ResetPlayer()
    {
        if (_player == null) return;
        _player.RoundIsPlaying = true;
        _player.ResetPose();
    }

    private void DestroyRuntimeActors()
    {
        foreach (var actor in _runtimeActors)
            CurrentScene.Destroy(actor);
        _runtimeActors.Clear();
    }

    private void SpawnNextOrb()
    {
        if (_phase != ArenaPhase.Playing || _orbSpawns.Count == 0)
            return;

        var point = _orbSpawns[GameRandom.Range(0, _orbSpawns.Count)];
        var orb = CurrentScene.Spawn<Orb>(
            point.WorldPosition, "RuntimeCrystal");

        var loaded = ResourceManager.LoadV3d(
            "assets/tutorials/models/crystal.v3d");
        if (loaded?.PrimaryNode != null)
            orb.AddChild(loaded.PrimaryNode);

        _runtimeActors.Add(orb);
    }

    private void SpawnHazards()
    {
        foreach (var point in _hazardSpawns)
        {
            var hazard = CurrentScene.Spawn<GameNode>(
                point.WorldPosition, "RuntimeHazard");
            hazard.AddTag("hazard");

            var loaded = ResourceManager.LoadV3d(
                "assets/tutorials/models/hazard_spike.v3d");
            if (loaded?.PrimaryNode != null)
                hazard.AddChild(loaded.PrimaryNode);

            CurrentScene.PlayFX(
                "fx/hazard-warning.particlefx.json", hazard.WorldPosition);

            _runtimeActors.Add(hazard);
        }
    }

    public void Collect(Orb orb)
    {
        if (_phase != ArenaPhase.Playing) return;

        var position = orb.WorldPosition;
        _runtimeActors.Remove(orb);
        CurrentScene.Destroy(orb);
        CurrentScene.PlayFX("fx/orb-collect.particlefx.json", position);

        _score++;
        RefreshHud();
        if (_score >= TargetScore)
            Finish(ArenaPhase.Won, "Arena cleared!");
        else
            _respawnTimer = 1f;
    }

    public override void UpdateState(FrameEventArgs args)
    {
        base.UpdateState(args);
        float dt = (float)args.Time;

        if (_phase == ArenaPhase.Playing)
        {
            _timeLeft = MathF.Max(0f, _timeLeft - dt);
            RefreshTime();
            if (_timeLeft == 0f)
                Finish(ArenaPhase.Lost, "Time expired");

            if (_respawnTimer >= 0f)
            {
                _respawnTimer -= dt;
                if (_respawnTimer <= 0f)
                {
                    _respawnTimer = -1f;
                    SpawnNextOrb();
                }
            }
        }

        if (CurrentInput.IsActionPressed("Restart") &&
            _phase != ArenaPhase.Playing)
            BeginRound();
    }

    private void Finish(ArenaPhase phase, string message)
    {
        _phase = phase;
        _respawnTimer = -1f;
        if (_player != null)
            _player.RoundIsPlaying = false;
        if (_resultLabel != null)
            _resultLabel.Text = message + " Press Restart.";
    }

    private void RefreshHud()
    {
        if (_scoreLabel != null)
            _scoreLabel.Text = "Orbs: " + _score;
        RefreshTime();
    }

    private void RefreshTime()
    {
        if (_timeLabel != null)
            _timeLabel.Text = "Time: " + ((int)_timeLeft).ToString();
    }
}
