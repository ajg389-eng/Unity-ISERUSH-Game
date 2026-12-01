using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// In-game clock and Sims-style speed control.
/// Customer arrivals stop at 10 PM; the restaurant stays open until 10:30 PM to serve the remaining queue.
/// Pause sets Time.timeScale to 0 (simulation freezes) but UI input and camera still work.
/// </summary>
public class GameTimeManager : MonoBehaviour
{
    public static GameTimeManager Instance { get; private set; }

    public enum SpeedMode
    {
        Paused = 0,
        Play = 1,
        FastForward = 2,
        SuperFast = 3
    }

    public const string PauseTitleScreen = "TitleScreen";
    public const string PauseManagement = "Management";
    public const string PauseMenu = "PauseMenu";
    public const string PauseOnboarding = "OnboardingTutorial";

    [Header("Day schedule")]
    [Tooltip("Hour the shift starts (24h). Default 10 = 10 AM.")]
    public int dayStartHour = 10;
    [Tooltip("Hour the last customers may arrive (24h). Default 22 = 10 PM.")]
    public int dayEndHour = 22;
    [Tooltip("Extra in-game minutes after the last arrival for serving the remaining queue.")]
    public float customerServiceGraceMinutes = 30f;

    [Header("Timing")]
    [Tooltip("Real seconds per in-game hour at 1x speed.")]
    public float realSecondsPerGameHour = 60f;
    [Tooltip("Fallback rate used only if the fast-forward rate list is empty. Configure fastForwardRates for the rate selector.")]
    public float fastForwardTimeScale = 3f;
    [Tooltip("Rates cycled through by the fast-forward button. Normal speed remains available on Play.")]
    public float[] fastForwardRates = { 2f, 3f, 5f, 10f };
    [Tooltip("Unity time scale for debug super-speed.")]
    public float superFastTimeScale = 20f;
    [Tooltip("Pause automatically when the shift ends.")]
    public bool pauseAtDayEnd = true;

    public SpeedMode CurrentSpeed { get; private set; } = SpeedMode.Play;
    public int CurrentDay { get; private set; } = 1;
    public bool IsShiftOver { get; private set; }
    /// <summary>True once the current day's service window has begun, including while paused.</summary>
    public bool IsShiftInProgress => !IsShiftOver && CurrentMinutes > DayStartMinutes + 0.01f;

    /// <summary>Minutes from midnight (fractional).</summary>
    public float CurrentMinutes { get; private set; }

    public event Action OnSpeedChanged;
    public event Action OnTimeChanged;
    public event Action OnShiftEnding;
    public event Action OnDayEnded;
    public event Action OnDayStarted;

    readonly HashSet<string> externalPauseSources = new HashSet<string>();
    int selectedFastForwardRateIndex;
    int activeFastForwardRateIndex;

    float DayStartMinutes => dayStartHour * 60f;
    public float CustomerArrivalCutoffMinutes => dayEndHour * 60f;
    public float ShiftCloseMinutes => CustomerArrivalCutoffMinutes
        + Mathf.Max(0f, customerServiceGraceMinutes);
    float DayEndMinutes => ShiftCloseMinutes;
    float GameMinutesPerRealSecond => 60f / Mathf.Max(1f, realSecondsPerGameHour);
    public float CurrentFastForwardRate => GetFastForwardRate(activeFastForwardRateIndex);
    public float SelectedFastForwardRate => GetFastForwardRate(selectedFastForwardRateIndex);
    public int SelectedFastForwardRateIndex => selectedFastForwardRateIndex;
    public int FastForwardRateCount => GetFastForwardRateCount();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (FindFirstObjectByType<GameTimeManager>() != null) return;
        var go = new GameObject("GameTimeManager");
        go.AddComponent<GameTimeManager>();
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        ResetDayClock();
        TimeOfDaySkyboxController.EnsureOn(gameObject);
        CelestialBodyController.EnsureOn(gameObject);
    }

    void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    void Update()
    {
        ApplyTimeScale();

        // The tutorial is an isolated practice shift. Keep the simulation live so
        // workers, customers, stations, and player controls behave normally, but
        // do not advance the campaign clock or trigger the end of a day.
        if (Time.timeScale <= 0f || IsShiftOver || OnboardingTutorial.BlocksProgression
            || OnboardingTutorial.IsMilestoneTwoPracticeActive)
            return;

        CurrentMinutes += GameMinutesPerRealSecond * Time.deltaTime;

        if (CurrentMinutes >= DayEndMinutes)
        {
            CurrentMinutes = DayEndMinutes;
            EndShift();
        }

        OnTimeChanged?.Invoke();
    }

    public void ResetDayClock()
    {
        CurrentMinutes = DayStartMinutes;
        IsShiftOver = false;
        OnTimeChanged?.Invoke();
    }

    /// <summary>Mark service as started even before the clock advances on the next frame.</summary>
    public void BeginPlannedShift()
    {
        if (IsShiftOver) return;
        CurrentMinutes = Mathf.Max(CurrentMinutes, DayStartMinutes + 0.02f);
        OnTimeChanged?.Invoke();
    }

    public void StartNextDay()
    {
        if (IsShiftOver) MilestoneProgressManager.Instance?.PresentDayEndMilestone();
        CurrentDay++;
        ResetDayClock();
        SetSpeed(SpeedMode.Play);
        ProductionManager production = ProductionManager.Instance;
        if (production != null && production.orderConfig != null)
        {
            production.orderConfig.SyncMenuToActiveMilestoneObjectives();
            production.orderConfig.RefreshDemandScheduleForNewShift();
        }
        OnDayStarted?.Invoke();
    }

    /// <summary>Restores the saved campaign day before gameplay begins.</summary>
    public void RestoreDay(int day)
    {
        CurrentDay = Mathf.Max(1, day);
        ResetDayClock();
        SetSpeed(SpeedMode.Play);
    }

    public void RestoreCheckpoint(int day, float minutes)
    {
        CurrentDay = Mathf.Max(1, day);
        CurrentMinutes = Mathf.Clamp(minutes, DayStartMinutes, DayEndMinutes);
        IsShiftOver = false;
        SetSpeed(SpeedMode.Play);
        OnTimeChanged?.Invoke();
        if (CurrentMinutes >= DayEndMinutes) EndShift(false);
    }

    /// <summary>Debug helper that ends the shift through the normal day-end path.</summary>
    public bool DebugSkipToEndOfDay()
    {
        if (IsShiftOver || OnboardingTutorial.IsMilestoneTwoPracticeActive) return false;
        CurrentMinutes = DayEndMinutes;
        OnTimeChanged?.Invoke();
        EndShift();
        return true;
    }

    public void SetSpeed(SpeedMode mode)
    {
        if (IsShiftOver && mode != SpeedMode.Paused)
            return;

        bool rateChanged = mode == SpeedMode.FastForward
            && activeFastForwardRateIndex != selectedFastForwardRateIndex;
        if (mode == SpeedMode.FastForward)
            activeFastForwardRateIndex = selectedFastForwardRateIndex;

        bool speedChanged = CurrentSpeed != mode;
        if (!speedChanged && !rateChanged) return;
        CurrentSpeed = mode;
        ApplyTimeScale();
        OnSpeedChanged?.Invoke();
    }

    public void TogglePausePlay()
    {
        if (CurrentSpeed == SpeedMode.Paused)
            SetSpeed(SpeedMode.Play);
        else
            SetSpeed(SpeedMode.Paused);
    }

    /// <summary>Cycles the rate and immediately activates fast-forward at that rate.</summary>
    public void CycleFastForwardRate()
    {
        if (IsShiftOver) return;

        int rateCount = GetFastForwardRateCount();
        selectedFastForwardRateIndex = (selectedFastForwardRateIndex + 1) % rateCount;

        SetSpeed(SpeedMode.FastForward);
    }

    int GetFastForwardRateCount()
    {
        if (fastForwardRates == null || fastForwardRates.Length == 0)
            return 1;
        return fastForwardRates.Length;
    }

    float GetFastForwardRate(int index)
    {
        if (fastForwardRates == null || fastForwardRates.Length == 0)
            return Mathf.Max(1f, fastForwardTimeScale);
        index = Mathf.Clamp(index, 0, fastForwardRates.Length - 1);
        return Mathf.Max(1f, fastForwardRates[index]);
    }

    public void RequestExternalPause(string source)
    {
        if (string.IsNullOrEmpty(source)) return;
        externalPauseSources.Add(source);
        ApplyTimeScale();
    }

    public void ReleaseExternalPause(string source)
    {
        if (string.IsNullOrEmpty(source)) return;
        externalPauseSources.Remove(source);
        ApplyTimeScale();
    }

    public bool IsExternallyPaused => externalPauseSources.Count > 0;
    public bool IsSimulationPaused => Time.timeScale <= 0f;

    internal float PlanningDeliveryDeltaTime
    {
        get
        {
            if (IsShiftOver || CurrentSpeed == SpeedMode.Paused) return 0f;
            // Keep the kitchen and shift clock paused while the delivery advances.
            foreach (string source in externalPauseSources)
                if (source != ShiftPlanningUI.PauseSource && source != PauseManagement && source != PauseOnboarding)
                    return 0f;
            return Mathf.Min(Time.unscaledDeltaTime * RunningTimeScale(), Time.maximumDeltaTime);
        }
    }

    public int CurrentHour24 => Mathf.FloorToInt(CurrentMinutes / 60f) % 24;

    /// <summary>Customer rush periods are disabled; kept for older UI integrations.</summary>
    public bool IsRushHour => false;
    public string RushHourLabel => string.Empty;

    public string GetClockText()
    {
        int total = Mathf.FloorToInt(CurrentMinutes);
        int hour24 = (total / 60) % 24;
        int minute = total % 60;
        bool pm = hour24 >= 12;
        int hour12 = hour24 % 12;
        if (hour12 == 0) hour12 = 12;
        return $"{hour12}:{minute:00} {(pm ? "PM" : "AM")}";
    }

    public string GetDayText() => OnboardingTutorial.BlocksProgression
        ? "Tutorial"
        : "Day " + CurrentDay;

    void ApplyTimeScale()
    {
        if (externalPauseSources.Count > 0 || CurrentSpeed == SpeedMode.Paused || IsShiftOver)
        {
            Time.timeScale = 0f;
            return;
        }

        Time.timeScale = RunningTimeScale();
    }

    float RunningTimeScale() => CurrentSpeed switch
    {
        SpeedMode.SuperFast => Mathf.Max(1f, superFastTimeScale),
        SpeedMode.FastForward => CurrentFastForwardRate,
        _ => 1f
    };

    public string GetSpeedLabel()
    {
        switch (CurrentSpeed)
        {
            case SpeedMode.Paused: return "Paused";
            case SpeedMode.Play: return "1x";
            case SpeedMode.FastForward: return $"{CurrentFastForwardRate:0.##}x";
            case SpeedMode.SuperFast: return $"{superFastTimeScale:0.##}x";
            default: return CurrentSpeed.ToString();
        }
    }

    void EndShift(bool recordShiftResult = true)
    {
        if (IsShiftOver) return;
        IsShiftOver = true;
        if (MissionListUI.Instance?.IsOpen == true)
            MissionListUI.Instance.SetVisible(false);
        if (pauseAtDayEnd)
            SetSpeed(SpeedMode.Paused);
        if (recordShiftResult)
        {
            StoreStatisticsManager.Instance?.RecordShiftCompleted(CurrentDay);
            OnShiftEnding?.Invoke();
            ProductionManager.Instance?.ApplyShiftOperatingCosts();
        }
        // Clear service state before the end-of-day autosave and summary.
        CustomerAI.DespawnAllCustomers();
        ProductionManager.ClearShiftProduction();
        IngredientDeliveryService.Instance?.ClearDroppedParcels();
        OnDayEnded?.Invoke();
        TutorialVoiceEvents.Raise(TutorialVoiceEventId.DayEnded);
    }
}

/// <summary>
/// Drives the imported Customizable Skybox "Stylized/Sky" shader from the game clock.
/// Values are based on the package's Day1, Sunset5, and Night4 material presets.
/// </summary>
public sealed class TimeOfDaySkyboxController : MonoBehaviour
{
    const string SkyShaderName = "Stylized/Sky";

    static readonly int SkyTop = Shader.PropertyToID("_SkyGradientTop");
    static readonly int SkyBottom = Shader.PropertyToID("_SkyGradientBottom");
    static readonly int SkyExponent = Shader.PropertyToID("_SkyGradientExponent");
    static readonly int SunDiscColor = Shader.PropertyToID("_SunDiscColor");
    static readonly int SunDiscMultiplier = Shader.PropertyToID("_SunDiscMultiplier");
    static readonly int SunDiscExponent = Shader.PropertyToID("_SunDiscExponent");
    static readonly int SunHaloColor = Shader.PropertyToID("_SunHaloColor");
    static readonly int SunHaloExponent = Shader.PropertyToID("_SunHaloExponent");
    static readonly int SunHaloContribution = Shader.PropertyToID("_SunHaloContribution");
    static readonly int HorizonColor = Shader.PropertyToID("_HorizonLineColor");
    static readonly int HorizonExponent = Shader.PropertyToID("_HorizonLineExponent");
    static readonly int HorizonContribution = Shader.PropertyToID("_HorizonLineContribution");

    struct SkyPreset
    {
        public Color top;
        public Color bottom;
        public float gradientExponent;
        public Color sun;
        public float sunMultiplier;
        public float sunExponent;
        public Color halo;
        public float haloExponent;
        public float haloContribution;
        public Color horizon;
        public float horizonExponent;
        public float horizonContribution;
    }

    static readonly SkyPreset Day = new SkyPreset
    {
        top = new Color(0.1725f, 0.5686f, 0.6941f, 1f),
        bottom = new Color(0.7647f, 0.8157f, 0.8510f, 1f),
        gradientExponent = 2.5f,
        sun = Color.white,
        sunMultiplier = 25f,
        sunExponent = 125000f,
        halo = new Color(0.8980f, 0.8333f, 0.6667f, 1f),
        haloExponent = 125f,
        haloContribution = 0.5f,
        horizon = new Color(0.7922f, 0.8708f, 0.9059f, 1f),
        horizonExponent = 4f,
        horizonContribution = 0.177f
    };

    static readonly SkyPreset Sunset = new SkyPreset
    {
        top = new Color(0.2336f, 0.2368f, 0.7059f, 1f),
        bottom = new Color(0.4853f, 0.3354f, 0.4853f, 1f),
        gradientExponent = 0.25f,
        sun = new Color(1f, 0.9412f, 0.8706f, 1f),
        sunMultiplier = 100000f,
        sunExponent = 100000f,
        halo = new Color(1f, 0.3738f, 0.0980f, 1f),
        haloExponent = 250f,
        haloContribution = 0.5f,
        horizon = new Color(0.8549f, 0.7765f, 0.8471f, 1f),
        horizonExponent = 5f,
        horizonContribution = 0.32f
    };

    static readonly SkyPreset Night = new SkyPreset
    {
        top = new Color(0.035f, 0.065f, 0.13f, 1f),
        bottom = new Color(0.09f, 0.14f, 0.20f, 1f),
        gradientExponent = 0.75f,
        sun = new Color(0.64f, 0.76f, 0.86f, 1f),
        sunMultiplier = 500f,
        sunExponent = 250000f,
        halo = new Color(0.0476f, 0.8088f, 0.7143f, 1f),
        haloExponent = 500f,
        haloContribution = 0.04f,
        horizon = new Color(0.10f, 0.15f, 0.21f, 1f),
        horizonExponent = 12.3f,
        horizonContribution = 0.121f
    };

    Material originalSkybox;
    Material runtimeSkybox;
    GameTimeManager clock;
    const float SkyRefreshInterval = 0.1f;
    const float EnvironmentRefreshInterval = 30f;
    float lastAppliedMinutes = float.MinValue;
    float nextSkyRefresh;
    float nextEnvironmentRefresh;
    Color lastEnvironmentSkyColor;
    Color lastEnvironmentGroundColor;
    float lastEnvironmentDaylight;
    Light daylightSource;
    float originalSunIntensity;
    Color originalSunColor;
    Quaternion originalSunRotation;
    LightShadows originalSunShadows;
    float originalShadowStrength;
    float originalAmbientIntensity;
    float originalReflectionIntensity;
    AmbientMode originalAmbientMode;
    Color originalAmbientSky;
    Color originalAmbientEquator;
    Color originalAmbientGround;
    ColorAdjustments colorAdjustments;
    WhiteBalance whiteBalance;
    Vignette vignette;
    bool lightingCaptured;

    public static void EnsureOn(GameObject host)
    {
        if (host != null && host.GetComponent<TimeOfDaySkyboxController>() == null)
            host.AddComponent<TimeOfDaySkyboxController>();
    }

    void Awake()
    {
        clock = GetComponent<GameTimeManager>();
        originalSkybox = RenderSettings.skybox;
        Shader shader = Shader.Find(SkyShaderName);
        if (shader == null)
        {
            Debug.LogWarning("Time-of-day skybox could not find the Customizable Skybox shader: " + SkyShaderName);
            enabled = false;
            return;
        }

        runtimeSkybox = originalSkybox != null && originalSkybox.shader == shader
            ? new Material(originalSkybox)
            : new Material(shader);
        runtimeSkybox.name = "Time Of Day Skybox (Runtime)";
        RenderSettings.skybox = runtimeSkybox;
        daylightSource = RenderSettings.sun;
        if (daylightSource == null)
        {
            foreach (Light candidate in FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                if (candidate.type != LightType.Directional || !candidate.isActiveAndEnabled) continue;
                if (daylightSource == null || candidate.intensity > daylightSource.intensity)
                    daylightSource = candidate;
            }
        }
        if (daylightSource != null)
        {
            originalSunIntensity = daylightSource.intensity;
            originalSunColor = daylightSource.color;
            originalSunRotation = daylightSource.transform.rotation;
            originalSunShadows = daylightSource.shadows;
            originalShadowStrength = daylightSource.shadowStrength;
        }
        originalAmbientIntensity = RenderSettings.ambientIntensity;
        originalReflectionIntensity = RenderSettings.reflectionIntensity;
        originalAmbientMode = RenderSettings.ambientMode;
        originalAmbientSky = RenderSettings.ambientSkyColor;
        originalAmbientEquator = RenderSettings.ambientEquatorColor;
        originalAmbientGround = RenderSettings.ambientGroundColor;
        ConfigurePostProcessing();
        lightingCaptured = true;
        ApplySky(forceEnvironmentRefresh: true);
    }

    void ConfigurePostProcessing()
    {
        Volume selected = null;
        foreach (Volume candidate in FindObjectsByType<Volume>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
        {
            if (candidate == null || !candidate.isGlobal || candidate.sharedProfile == null) continue;
            if (selected == null || candidate.priority > selected.priority)
                selected = candidate;
        }
        if (selected == null) return;

        VolumeProfile profile = selected.profile;
        if (!profile.TryGet(out colorAdjustments))
            colorAdjustments = profile.Add<ColorAdjustments>(true);
        if (!profile.TryGet(out whiteBalance))
            whiteBalance = profile.Add<WhiteBalance>(true);
        profile.TryGet(out vignette);

        colorAdjustments.postExposure.overrideState = true;
        colorAdjustments.contrast.overrideState = true;
        colorAdjustments.saturation.overrideState = true;
        whiteBalance.temperature.overrideState = true;
        whiteBalance.tint.overrideState = true;
        if (vignette != null)
            vignette.intensity.overrideState = true;
    }

    void Update()
    {
        if (clock == null)
            clock = GameTimeManager.Instance;
        ApplySky(forceEnvironmentRefresh: false);
    }

    void ApplySky(bool forceEnvironmentRefresh)
    {
        if (runtimeSkybox == null || clock == null) return;
        float minutes = clock.CurrentMinutes;
        if (!forceEnvironmentRefresh && (Time.unscaledTime < nextSkyRefresh
            || Mathf.Abs(minutes - lastAppliedMinutes) < 0.1f))
            return;
        nextSkyRefresh = Time.unscaledTime + SkyRefreshInterval;

        float hour = minutes / 60f;
        SkyPreset value;
        if (hour < 16f)
            value = Day;
        else if (hour < 18f)
            value = Lerp(Day, Sunset, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(16f, 18f, hour)));
        else if (hour < 20f)
            value = Lerp(Sunset, Night, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(18f, 20f, hour)));
        else
            value = Night;

        SetPreset(value);
        float daylight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(6f, 9f, hour))
            * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(17f, 20f, hour)));
        runtimeSkybox.SetFloat("_WeatherDaylight", daylight);
        float cloudVisibility = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(6f, 9f, hour))
            * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(16f, 18f, hour)));
        runtimeSkybox.SetFloat("_CloudVisibility", cloudVisibility);
        float sunsetWarmth = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(15.5f, 18f, hour))
            * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(18.5f, 20.5f, hour)));
        float night = 1f - daylight;

        // Match the key light to the visible sun or moon. At night the moon becomes
        // a soft fill light, keeping the kitchen readable without looking like noon.
        if (daylightSource != null)
        {
            float phase = ((hour - 6f) / 14f) * Mathf.PI;
            Vector3 sunDirection = new Vector3(-Mathf.Cos(phase), Mathf.Sin(phase), 0.28f).normalized;
            Vector3 keyDirection = sunDirection.y > -0.04f ? sunDirection : -sunDirection;
            daylightSource.transform.rotation = Quaternion.LookRotation(-keyDirection, Vector3.up);
            Color warm = new Color(1f, 0.72f, 0.48f, 1f);
            Color moon = new Color(0.60f, 0.72f, 1f, 1f);
            daylightSource.color = Color.Lerp(Color.Lerp(originalSunColor, warm, sunsetWarmth), moon, night * 0.72f);
            daylightSource.intensity = originalSunIntensity * Mathf.Lerp(0.62f, 1f, daylight);
            daylightSource.shadowStrength = Mathf.Lerp(0.38f, Mathf.Min(originalShadowStrength, 0.82f), daylight);
        }
        // The night sky is intentionally dark, so use a low-contrast ambient fill
        // instead of spawning visible fixtures on the restaurant walls.
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = Color.Lerp(
            new Color(0.24f, 0.30f, 0.42f, 1f),
            new Color(0.62f, 0.69f, 0.78f, 1f), daylight);
        RenderSettings.ambientEquatorColor = Color.Lerp(
            new Color(0.17f, 0.21f, 0.29f, 1f),
            new Color(0.40f, 0.43f, 0.48f, 1f), daylight);
        RenderSettings.ambientGroundColor = Color.Lerp(
            new Color(0.10f, 0.12f, 0.17f, 1f),
            new Color(0.23f, 0.22f, 0.20f, 1f), daylight);
        RenderSettings.ambientIntensity = originalAmbientIntensity * Mathf.Lerp(0.92f, 1f, daylight);
        RenderSettings.reflectionIntensity = originalReflectionIntensity * Mathf.Lerp(0.72f, 1f, daylight);
        ApplyPostProcessing(daylight, sunsetWarmth);
        runtimeSkybox.SetFloat("_WeatherTime", minutes * 0.008f);
        runtimeSkybox.SetFloat("_ConstellationIndex", (clock.CurrentDay - 1) % 3);
        lastAppliedMinutes = minutes;

        // Ambient lighting is supplied explicitly above. Recapturing the sky
        // cubemap every five seconds did unnecessary GPU work even through the
        // long, unchanged daytime preset. Refresh reflections only after a
        // noticeable palette change, with a real-time limit during fast-forward.
        bool environmentChanged = Mathf.Abs(daylight - lastEnvironmentDaylight) >= 0.1f
            || MaxColorDifference(value.top, lastEnvironmentSkyColor) >= 0.08f
            || MaxColorDifference(value.bottom, lastEnvironmentGroundColor) >= 0.08f;
        if (forceEnvironmentRefresh
            || (environmentChanged && Time.unscaledTime >= nextEnvironmentRefresh))
        {
            DynamicGI.UpdateEnvironment();
            nextEnvironmentRefresh = Time.unscaledTime + EnvironmentRefreshInterval;
            lastEnvironmentDaylight = daylight;
            lastEnvironmentSkyColor = value.top;
            lastEnvironmentGroundColor = value.bottom;
        }
    }

    static float MaxColorDifference(Color a, Color b)
    {
        return Mathf.Max(Mathf.Abs(a.r - b.r), Mathf.Abs(a.g - b.g), Mathf.Abs(a.b - b.b));
    }

    void ApplyPostProcessing(float daylight, float sunsetWarmth)
    {
        float night = 1f - daylight;
        if (colorAdjustments != null)
        {
            colorAdjustments.postExposure.value = Mathf.Lerp(0.42f, 0f, daylight) + sunsetWarmth * 0.04f;
            colorAdjustments.contrast.value = Mathf.Lerp(4f, 3f, daylight);
            colorAdjustments.saturation.value = Mathf.Lerp(-1f, 2f, daylight);
        }
        if (whiteBalance != null)
        {
            whiteBalance.temperature.value = sunsetWarmth * 11f - night * 6f;
            whiteBalance.tint.value = sunsetWarmth * 2f;
        }
        if (vignette != null)
            vignette.intensity.value = Mathf.Lerp(0.10f, 0.16f, daylight);
    }

    void SetPreset(SkyPreset value)
    {
        runtimeSkybox.SetColor(SkyTop, value.top);
        runtimeSkybox.SetColor(SkyBottom, value.bottom);
        runtimeSkybox.SetFloat(SkyExponent, value.gradientExponent);
        runtimeSkybox.SetColor(SunDiscColor, value.sun);
        // The separate emissive sun mesh is the visible disc. Keep the shader's own
        // directional-light disc disabled so two suns never appear.
        runtimeSkybox.SetFloat(SunDiscMultiplier, 0f);
        runtimeSkybox.SetFloat(SunDiscExponent, value.sunExponent);
        runtimeSkybox.SetColor(SunHaloColor, value.halo);
        runtimeSkybox.SetFloat(SunHaloExponent, value.haloExponent);
        runtimeSkybox.SetFloat(SunHaloContribution, value.haloContribution);
        runtimeSkybox.SetColor(HorizonColor, value.horizon);
        runtimeSkybox.SetFloat(HorizonExponent, value.horizonExponent);
        runtimeSkybox.SetFloat(HorizonContribution, value.horizonContribution);
    }

    static SkyPreset Lerp(SkyPreset a, SkyPreset b, float t)
    {
        return new SkyPreset
        {
            top = Color.Lerp(a.top, b.top, t),
            bottom = Color.Lerp(a.bottom, b.bottom, t),
            gradientExponent = Mathf.Lerp(a.gradientExponent, b.gradientExponent, t),
            sun = Color.Lerp(a.sun, b.sun, t),
            sunMultiplier = Mathf.Lerp(a.sunMultiplier, b.sunMultiplier, t),
            sunExponent = Mathf.Lerp(a.sunExponent, b.sunExponent, t),
            halo = Color.Lerp(a.halo, b.halo, t),
            haloExponent = Mathf.Lerp(a.haloExponent, b.haloExponent, t),
            haloContribution = Mathf.Lerp(a.haloContribution, b.haloContribution, t),
            horizon = Color.Lerp(a.horizon, b.horizon, t),
            horizonExponent = Mathf.Lerp(a.horizonExponent, b.horizonExponent, t),
            horizonContribution = Mathf.Lerp(a.horizonContribution, b.horizonContribution, t)
        };
    }

    void OnDestroy()
    {
        if (RenderSettings.skybox == runtimeSkybox)
            RenderSettings.skybox = originalSkybox;
        if (lightingCaptured)
        {
            if (daylightSource != null)
            {
                daylightSource.intensity = originalSunIntensity;
                daylightSource.color = originalSunColor;
                daylightSource.transform.rotation = originalSunRotation;
                daylightSource.shadows = originalSunShadows;
                daylightSource.shadowStrength = originalShadowStrength;
            }
            RenderSettings.ambientIntensity = originalAmbientIntensity;
            RenderSettings.reflectionIntensity = originalReflectionIntensity;
            RenderSettings.ambientMode = originalAmbientMode;
            RenderSettings.ambientSkyColor = originalAmbientSky;
            RenderSettings.ambientEquatorColor = originalAmbientEquator;
            RenderSettings.ambientGroundColor = originalAmbientGround;
        }
        if (runtimeSkybox != null)
            Destroy(runtimeSkybox);
    }
}

/// <summary>Creates billboarded emissive sun and moon circles that orbit with the game clock.</summary>
public sealed class CelestialBodyController : MonoBehaviour
{
    const float SunriseHour = 6f;
    const float SunsetHour = 20f;

    GameTimeManager clock;
    Camera viewCamera;
    Transform sun;
    Transform moon;
    Mesh circleMesh;
    Material sunMaterial;
    Material moonMaterial;
    Mesh moonPhaseMesh;
    int moonPhaseDay = -1;

    public static void EnsureOn(GameObject host)
    {
        if (host != null && host.GetComponent<CelestialBodyController>() == null)
            host.AddComponent<CelestialBodyController>();
    }

    void Awake()
    {
        clock = GetComponent<GameTimeManager>();
        circleMesh = CreateCircleMesh(48);
        sunMaterial = CreateEmissiveMaterial("Sun Emissive", new Color(4.5f, 2.8f, 0.65f, 1f));
        moonMaterial = CreateEmissiveMaterial("Moon Emissive", new Color(1.15f, 1.45f, 2.2f, 1f));
        sun = CreateBody("Time Of Day Sun", sunMaterial).transform;
        moon = CreateBody("Time Of Day Moon", moonMaterial).transform;
    }

    GameObject CreateBody(string bodyName, Material material)
    {
        var body = new GameObject(bodyName);
        body.transform.SetParent(transform, false);
        var filter = body.AddComponent<MeshFilter>();
        filter.sharedMesh = circleMesh;
        var renderer = body.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        return body;
    }

    static Mesh CreateCircleMesh(int segments)
    {
        segments = Mathf.Max(12, segments);
        var vertices = new Vector3[segments + 1];
        var triangles = new int[segments * 3];
        vertices[0] = Vector3.zero;
        for (int i = 0; i < segments; i++)
        {
            float angle = i * Mathf.PI * 2f / segments;
            vertices[i + 1] = new Vector3(Mathf.Cos(angle) * 0.5f, Mathf.Sin(angle) * 0.5f, 0f);
            int next = (i + 1) % segments;
            int triangle = i * 3;
            // Reverse winding so the face points toward a camera located behind local Z.
            triangles[triangle] = 0;
            triangles[triangle + 1] = next + 1;
            triangles[triangle + 2] = i + 1;
        }

        var mesh = new Mesh { name = "Celestial Circle (Runtime)" };
        mesh.vertices = vertices;
        mesh.triangles = triangles;
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    static Material CreateEmissiveMaterial(string materialName, Color hdrColor)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Unlit/Color");
        if (shader == null)
            return null;

        var material = new Material(shader) { name = materialName + " (Runtime)" };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", hdrColor);
        if (material.HasProperty("_Color")) material.SetColor("_Color", hdrColor);
        if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", hdrColor);
        if (material.HasProperty("_Cull")) material.SetFloat("_Cull", 0f);
        material.EnableKeyword("_EMISSION");
        return material;
    }

    void LateUpdate()
    {
        if (clock == null)
            clock = GameTimeManager.Instance;
        if (viewCamera == null || !viewCamera.isActiveAndEnabled)
            viewCamera = Camera.main != null ? Camera.main : FindFirstObjectByType<Camera>();
        if (clock == null || viewCamera == null || sun == null || moon == null)
            return;

        UpdateMoonPhase();

        float hour = clock.CurrentMinutes / 60f;
        float phase = ((hour - SunriseHour) / (SunsetHour - SunriseHour)) * Mathf.PI;
        Vector3 sunDirection = new Vector3(-Mathf.Cos(phase), Mathf.Sin(phase), 0.28f).normalized;
        Vector3 moonDirection = -sunDirection;

        float distance = Mathf.Clamp(viewCamera.farClipPlane * 0.65f, 80f, 500f);
        float baseDiameter = distance * 0.055f;
        PositionBody(sun, sunDirection, distance, baseDiameter, sunDirection.y > -0.04f);
        PositionBody(moon, moonDirection, distance, baseDiameter * 0.78f, moonDirection.y > -0.04f);
    }

    void PositionBody(Transform body, Vector3 direction, float distance, float diameter, bool visible)
    {
        body.gameObject.SetActive(visible);
        if (!visible) return;
        body.position = viewCamera.transform.position + direction * distance;
        body.rotation = Quaternion.LookRotation(direction, Vector3.up);
        body.localScale = Vector3.one * diameter;
    }

    void UpdateMoonPhase()
    {
        if (moonPhaseDay == clock.CurrentDay) return;
        moonPhaseDay = clock.CurrentDay;
        float fullness = Mathf.Lerp(0.15f, 1f, Mathf.Clamp01((moonPhaseDay - 1f) / 6f));
        const int segments = 48;
        var vertices = new Vector3[(segments + 1) * 2];
        var triangles = new int[segments * 6];
        for (int i = 0; i <= segments; i++)
        {
            float angle = Mathf.Lerp(-Mathf.PI * 0.5f, Mathf.PI * 0.5f, i / (float)segments);
            float y = Mathf.Sin(angle) * 0.5f;
            float rim = Mathf.Cos(angle) * 0.5f;
            vertices[i * 2] = new Vector3((1f - 2f * fullness) * rim, y, 0);
            vertices[i * 2 + 1] = new Vector3(rim, y, 0);
            if (i == segments) continue;
            int t = i * 6, v = i * 2;
            triangles[t] = v; triangles[t+1] = v+2; triangles[t+2] = v+1;
            triangles[t+3] = v+1; triangles[t+4] = v+2; triangles[t+5] = v+3;
        }
        if (moonPhaseMesh == null) moonPhaseMesh = new Mesh { name = "Daily Moon Phase" };
        moonPhaseMesh.Clear();
        moonPhaseMesh.vertices = vertices;
        moonPhaseMesh.triangles = triangles;
        moonPhaseMesh.RecalculateNormals();
        moonPhaseMesh.RecalculateBounds();
        moon.GetComponent<MeshFilter>().sharedMesh = moonPhaseMesh;
    }

    void OnDestroy()
    {
        if (sun != null) Destroy(sun.gameObject);
        if (moon != null) Destroy(moon.gameObject);
        if (sunMaterial != null) Destroy(sunMaterial);
        if (moonMaterial != null) Destroy(moonMaterial);
        if (circleMesh != null) Destroy(circleMesh);
        if (moonPhaseMesh != null) Destroy(moonPhaseMesh);
    }
}
