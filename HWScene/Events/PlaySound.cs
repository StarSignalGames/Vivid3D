using System;
using System.ComponentModel;
using System.IO;
using Virtual3D.Audio;
using Virtual3D.Core;
using Virtual3D.UI;
using Virtual3D.World;

/// <summary>
/// Plays a one-shot sound. With Wait Until Complete enabled, the event sequence
/// does not continue until playback finishes.
/// </summary>
public class PlaySound : CustomEvent
{
    private GameSound? _sound;
    private Channel? _channel;
    private bool _playing;

    [Category("Audio")]
    [DisplayName("File Name")]
    [Description("Project-relative or absolute path to a .wav / .mp3 file.")]
    public string FileName { get; set; } = "";

    [Category("Audio")]
    [Range(0f, 4f)]
    public float Volume { get; set; } = 1f;

    [Category("Audio")]
    [DisplayName("Effected By Time Tracks")]
    [Description("When enabled, pitch follows cinematic time-track speed while playing.")]
    public bool AffectedByTimeTracks { get; set; } = true;

    public override bool Complete => !_playing || _channel == null || !_channel.IsPlaying;

    public override void Execute(CustomEventContext context)
    {
        Release();
        _playing = false;

        if (string.IsNullOrWhiteSpace(FileName))
        {
            Console.WriteLine("[PlaySound] FileName is empty.");
            return;
        }

        if (!GameAudio.IsInitialized)
        {
            Console.WriteLine("[PlaySound] GameAudio is not initialized.");
            return;
        }

        try
        {
            string path = ResourceManager.GetPath(FileName);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                // Fall back to raw path (absolute / already resolved)
                path = FileName;
                if (!File.Exists(path))
                {
                    Console.WriteLine($"[PlaySound] Audio file not found: {FileName}");
                    return;
                }
            }

            path = ResourceManager.NormalizePath(path);
            _sound = GameSound.FromFile(path);
            _channel = new Channel();
            _channel.BindBuffer(_sound.BufferId);
            _channel.ConfigureAs2D(); // Event SFX are 2D (SoundNode is the 3D path)
            _channel.Volume = Volume;
            _channel.AffectedByTimeTracks = AffectedByTimeTracks;
            _channel.Looping = false;
            _channel.Play();
            _playing = true;
            Console.WriteLine($"[PlaySound] Playing '{FileName}' (wait={WaitUntilComplete}).");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlaySound] Failed to play '{FileName}': {ex.Message}");
            Release();
            _playing = false;
        }
    }

    public override void Update(float dt, CustomEventContext context)
    {
        if (!_playing) return;

        if (_channel == null || !_channel.IsPlaying)
        {
            Release();
            _playing = false;
        }
    }

    private void Release()
    {
        _channel?.Dispose();
        _channel = null;
        _sound?.Dispose();
        _sound = null;
    }
}
