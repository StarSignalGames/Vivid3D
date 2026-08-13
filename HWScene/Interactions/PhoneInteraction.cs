using System;
using Virtual3D.Core;
using Virtual3D.World;

/// <summary>
/// Phone ringer driven by global register <c>Phone Call</c>.
/// While that bool is true, plays <see cref="RingSound"/> once per second and flashes
/// <see cref="RingLight"/> for 0.2s on each ring. Missing register counts as false.
/// Clicking while the call is active starts <see cref="EventPath"/>.
/// </summary>
public class PhoneInteraction : NodeInteraction
{
    public const string PhoneCallRegister = "Phone Call";

    /// <summary>
    /// Scene sound node that plays the ring. Assign a <see cref="SoundNode"/> with your
    /// ring clip; prefer <c>StartOnPlay = false</c> so this script owns playback.
    /// </summary>
    public SoundNode? RingSound { get; set; }

    /// <summary>
    /// Light to flash on each ring. Drop a scene node that has a <see cref="GameLight3D"/>.
    /// </summary>
    public GameLight3D? RingLight { get; set; }

    /// <summary>Peak intensity while the light is flashing.</summary>
    public float FlashIntensity { get; set; } = 4f;

    /// <summary>
    /// .event started when the phone is clicked while <c>Phone Call</c> is true.
    /// Drop an event file onto this in the inspector.
    /// </summary>
    public string? EventPath { get; set; }

    private const float RingInterval = 1f;
    private const float FlashDuration = 0.2f;

    private float _ringTimer;
    private float _flashTimer;
    private float _savedIntensity;
    private bool _flashing;
    private bool _wasCallActive;

    public PhoneInteraction()
    {
        Name = "PhoneInteraction";
    }

    public static bool IsPhoneCallActive => Register.GetOrDefault(PhoneCallRegister, false);

    public override void Clicked()
    {
        if (!IsActive || !IsPhoneCallActive)
            return;

        if (string.IsNullOrWhiteSpace(EventPath))
        {
            Console.WriteLine("[PhoneInteraction] EventPath is empty.");
            return;
        }

        EventRunner.Start(EventPath);
        DisablePhone();
    }

    /// <summary>Stops ring/flash, clears the call register, and deactivates this interaction.</summary>
    private void DisablePhone()
    {
        Register.Set(PhoneCallRegister, false);
        _ringTimer = 0f;
        _wasCallActive = false;
        RingSound?.StopSound();
        EndFlashIfNeeded();
        IsActive = false;
    }

    public override void UpdateInteraction(float dt)
    {
        if (!IsActive || !IsPhoneCallActive)
        {
            _ringTimer = 0f;
            _wasCallActive = false;
            EndFlashIfNeeded();
            return;
        }

        // Ring immediately when the call starts, then every RingInterval.
        if (!_wasCallActive)
        {
            _wasCallActive = true;
            _ringTimer = 0f;
            PlayRing();
            BeginFlash();
        }
        else
        {
            _ringTimer += dt;
            if (_ringTimer >= RingInterval)
            {
                _ringTimer -= RingInterval;
                PlayRing();
                BeginFlash();
            }
        }

        UpdateFlash(dt);
    }

    private void PlayRing()
    {
        if (RingSound == null)
            return;

        RingSound.Play();
    }

    private void BeginFlash()
    {
        if (RingLight == null)
            return;

        if (!_flashing)
            _savedIntensity = RingLight.Intensity;

        _flashing = true;
        _flashTimer = FlashDuration;
        RingLight.Intensity = FlashIntensity;
    }

    private void UpdateFlash(float dt)
    {
        if (!_flashing)
            return;

        _flashTimer -= dt;
        if (_flashTimer <= 0f)
            EndFlashIfNeeded();
    }

    private void EndFlashIfNeeded()
    {
        if (!_flashing)
            return;

        _flashing = false;
        _flashTimer = 0f;
        if (RingLight != null)
            RingLight.Intensity = _savedIntensity;
    }
}
