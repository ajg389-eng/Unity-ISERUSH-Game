using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Sims-style clock and speed controls. Lives on TopHudBar/TimeSection.
/// </summary>
public class GameTimeUI : MonoBehaviour
{
    [Header("References")]
    public GameTimeManager timeManager;
    public TextMeshProUGUI dayText;
    public TextMeshProUGUI clockText;
    public TextMeshProUGUI speedMultiplierText;
    public TextMeshProUGUI rushText;
    public Button pauseButton;
    public Button playButton;
    public Button fastForwardRateButton;
    public Button fastForwardButton;

    Image pauseHighlight;
    Image playHighlight;
    Image fastForwardRateHighlight;
    Image fastHighlight;
    TopHudBar cachedBar;
    RectTransform cachedSpeedStrip;
    bool displayStateValid;
    int displayedDay;
    int displayedMinute;
    GameTimeManager.SpeedMode displayedSpeed;
    float displayedSelectedRate;
    float displayedActiveRate;
    float displayedSuperFastRate;
    bool displayedShiftOver;
    bool displayedTutorial;

    void Awake()
    {
        if (timeManager == null)
            timeManager = GameTimeManager.Instance ?? FindFirstObjectByType<GameTimeManager>();

        BindReferences();
        if (clockText == null && transform.childCount == 0)
            BuildDefaultLayout();
        TuneTimeRow();
        EnsureSpeedStrip();

        CacheButtonHighlights();
        WireButtons();
    }

    void OnEnable()
    {
        displayStateValid = false;
        if (timeManager != null)
        {
            timeManager.OnTimeChanged += Refresh;
            timeManager.OnSpeedChanged += Refresh;
            timeManager.OnDayEnded += Refresh;
            timeManager.OnDayStarted += Refresh;
        }
        EnsureSpeedStrip();
        CacheButtonHighlights();
        WireButtons();
        TuneTimeRow();
        Refresh();
    }

    void OnDisable()
    {
        if (timeManager != null)
        {
            timeManager.OnTimeChanged -= Refresh;
            timeManager.OnSpeedChanged -= Refresh;
            timeManager.OnDayEnded -= Refresh;
            timeManager.OnDayStarted -= Refresh;
        }
    }

    void Update()
    {
        if (timeManager == null)
        {
            timeManager = GameTimeManager.Instance;
            if (timeManager != null)
            {
                timeManager.OnTimeChanged += Refresh;
                timeManager.OnSpeedChanged += Refresh;
                timeManager.OnDayEnded += Refresh;
                timeManager.OnDayStarted += Refresh;
                Refresh();
            }
        }
        Refresh();
    }

    void BindReferences()
    {
        displayStateValid = false;
        if (dayText == null)
            dayText = FindComponentByNames<TextMeshProUGUI>("DayText", "Day");

        if (clockText == null)
            clockText = FindComponentByNames<TextMeshProUGUI>("ClockText", "Clock", "TimeText");
        if (speedMultiplierText == null)
            speedMultiplierText = FindComponentByNames<TextMeshProUGUI>("SpeedMultiplierText");
        if (rushText == null)
            rushText = FindComponentByNames<TextMeshProUGUI>("RushText");

        if (pauseButton == null)
            pauseButton = FindComponentByNames<Button>("PauseButton", "||");

        if (playButton == null)
            playButton = FindComponentByNames<Button>("PlayButton", ">");

        if (fastForwardButton == null)
            fastForwardButton = FindComponentByNames<Button>("FastForwardButton", "FastButton", ">>");
    }

    void BuildDefaultLayout()
    {
        if (GetComponentInParent<TopHudBar>() != null)
        {
            BuildTimeRow(transform);
            return;
        }

        var rt = GetComponent<RectTransform>();
        if (rt == null) rt = gameObject.AddComponent<RectTransform>();

        rt.anchorMin = new Vector2(0.5f, 1f);
        rt.anchorMax = new Vector2(0.5f, 1f);
        rt.pivot = new Vector2(0.5f, 1f);
        rt.anchoredPosition = new Vector2(0f, -12f);
        rt.sizeDelta = new Vector2(420f, 56f);

        if (GetComponent<Image>() == null)
        {
            var bg = gameObject.AddComponent<Image>();
            bg.color = new Color(0.08f, 0.08f, 0.12f, 0.88f);
            bg.raycastTarget = true;
        }

        BuildTimeRow(transform);
    }

    void BuildTimeRow(Transform parent)
    {
        for (int i = parent.childCount - 1; i >= 0; i--)
            Destroy(parent.GetChild(i).gameObject);

        var row = new GameObject("Row", typeof(RectTransform));
        row.transform.SetParent(parent, false);
        var rowRt = (RectTransform)row.transform;
        rowRt.anchorMin = Vector2.zero;
        rowRt.anchorMax = Vector2.one;
        rowRt.offsetMin = Vector2.zero;
        rowRt.offsetMax = Vector2.zero;

        var hlg = row.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = 8f;
        hlg.padding = new RectOffset(0, 0, 0, 0);
        hlg.childAlignment = TextAnchor.MiddleCenter;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;

        dayText = CreateLabel(row.transform, "DayText", "Day 1", 18, 70f);
        dayText.fontStyle = FontStyles.Bold;
        dayText.color = new Color(0.85f, 0.88f, 0.95f, 1f);

        clockText = CreateLabel(row.transform, "ClockText", "10:00 AM", 20, 118f);
        clockText.fontStyle = FontStyles.Bold;
        clockText.overflowMode = TextOverflowModes.Truncate;
        clockText.enableWordWrapping = false;
        clockText.enableAutoSizing = true;
        clockText.fontSizeMin = 16;
        clockText.fontSizeMax = 20;

    }

    const string SpeedStripName = "SpeedControls";

    void EnsureSpeedStrip()
    {
        Transform host = transform.parent;
        var bar = GetComponentInParent<TopHudBar>();
        if (bar != null && bar.transform.parent != null)
            host = bar.transform.parent;
        if (host == null)
            host = transform;

        Transform existing = host.Find(SpeedStripName);
        if (existing == null && bar != null)
            existing = bar.transform.Find(SpeedStripName);

        GameObject strip;
        if (existing != null)
        {
            strip = existing.gameObject;
        }
        else
        {
            strip = new GameObject(SpeedStripName, typeof(RectTransform), typeof(HorizontalLayoutGroup));
        }

        if (strip.transform.parent != host)
            strip.transform.SetParent(host, false);

        var ignore = strip.GetComponent<LayoutElement>() ?? strip.AddComponent<LayoutElement>();
        ignore.ignoreLayout = true;

        var hlg = strip.GetComponent<HorizontalLayoutGroup>() ?? strip.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = 6f;
        hlg.padding = new RectOffset(0, 0, 0, 0);
        hlg.childAlignment = TextAnchor.MiddleCenter;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;

        if (pauseButton == null)
            pauseButton = FindNamedButton(strip.transform, "PauseButton");
        if (playButton == null)
            playButton = FindNamedButton(strip.transform, "PlayButton");
        if (fastForwardButton == null)
            fastForwardButton = FindNamedButton(strip.transform, "FastButton") ?? FindNamedButton(strip.transform, "FastForwardButton");
        if (fastForwardRateButton == null)
            fastForwardRateButton = FindNamedButton(strip.transform, "FastForwardRateButton");

        if (pauseButton != null && pauseButton.transform.parent != strip.transform)
            pauseButton.transform.SetParent(strip.transform, false);
        if (playButton != null && playButton.transform.parent != strip.transform)
            playButton.transform.SetParent(strip.transform, false);
        if (fastForwardRateButton != null && fastForwardRateButton.transform.parent != strip.transform)
            fastForwardRateButton.transform.SetParent(strip.transform, false);
        if (fastForwardButton != null && fastForwardButton.transform.parent != strip.transform)
            fastForwardButton.transform.SetParent(strip.transform, false);

        if (pauseButton == null)
            pauseButton = CreateSpeedButton(strip.transform, "PauseButton", "||", out pauseHighlight);
        if (playButton == null)
            playButton = CreateSpeedButton(strip.transform, "PlayButton", ">", out playHighlight);
        if (fastForwardRateButton == null)
            fastForwardRateButton = CreateSpeedButton(strip.transform, "FastForwardRateButton", "2x", out fastForwardRateHighlight);
        if (fastForwardButton == null)
            fastForwardButton = CreateSpeedButton(strip.transform, "FastForwardButton", ">>", out fastHighlight);

        if (fastForwardRateHighlight == null && fastForwardRateButton != null)
            fastForwardRateHighlight = fastForwardRateButton.GetComponent<Image>();
        if (fastForwardRateButton != null)
        {
            LayoutElement rateSize = fastForwardRateButton.GetComponent<LayoutElement>()
                ?? fastForwardRateButton.gameObject.AddComponent<LayoutElement>();
            rateSize.minWidth = 42f;
            rateSize.preferredWidth = 42f;
            rateSize.flexibleWidth = 0f;
        }

        GameUITheme.ApplyCompactControlEffects(pauseButton);
        GameUITheme.ApplyCompactControlEffects(playButton);
        GameUITheme.ApplyCompactControlEffects(fastForwardRateButton);
        GameUITheme.ApplyCompactControlEffects(fastForwardButton);
        GameIconLibrary.ApplyToButton(pauseButton, GameIconId.Pause, 21f, 0f, true);
        GameIconLibrary.ApplyToButton(playButton, GameIconId.Play, 21f, 0f, true);
        ConfigureFastForwardButtonGlyph();

        pauseButton.transform.SetSiblingIndex(0);
        playButton.transform.SetSiblingIndex(1);
        fastForwardButton.transform.SetSiblingIndex(2);
        fastForwardRateButton.transform.SetSiblingIndex(3);

        var leftover = transform.Find("Row/Controls");
        if (leftover != null)
            Destroy(leftover.gameObject);

        cachedBar = bar;
        cachedSpeedStrip = strip.GetComponent<RectTransform>();
        RemoveSpeedMultiplierLabel(strip.transform);
        PositionSpeedStrip(cachedSpeedStrip, cachedBar);
    }

    static Button FindNamedButton(Transform root, string objectName)
    {
        foreach (var btn in root.GetComponentsInChildren<Button>(true))
        {
            if (btn != null && btn.gameObject.name == objectName)
                return btn;
        }
        return null;
    }

    void LateUpdate()
    {
        if (cachedSpeedStrip != null)
        {
            PositionSpeedStrip(cachedSpeedStrip, cachedBar);
            return;
        }
        Transform host = transform.parent;
        var bar = GetComponentInParent<TopHudBar>();
        if (bar != null && bar.transform.parent != null)
            host = bar.transform.parent;
        if (host == null) return;
        var strip = host.Find(SpeedStripName) as RectTransform;
        if (strip == null && bar != null)
            strip = bar.transform.Find(SpeedStripName) as RectTransform;
        if (strip != null)
        {
            cachedBar = bar;
            cachedSpeedStrip = strip;
            PositionSpeedStrip(strip, bar);
        }
    }

    static void PositionSpeedStrip(RectTransform strip, TopHudBar bar)
    {
        if (strip == null) return;
        Vector2 topCenter = new Vector2(0.5f, 1f);
        if (strip.anchorMin != topCenter) strip.anchorMin = topCenter;
        if (strip.anchorMax != topCenter) strip.anchorMax = topCenter;
        if (strip.pivot != topCenter) strip.pivot = topCenter;
        strip.localScale = Vector3.one * TopHudBar.HudScale;
        Vector2 size = new Vector2(202f, 36f);
        if (strip.sizeDelta != size) strip.sizeDelta = size;

        float y = -62f * TopHudBar.HudScale;
        if (bar != null)
        {
            var barRt = (RectTransform)bar.transform;
            y = barRt.anchoredPosition.y
                - barRt.rect.height * TopHudBar.HudScale
                - 6f * TopHudBar.HudScale;
        }
        Vector2 position = new Vector2(0f, y);
        if (strip.anchoredPosition != position) strip.anchoredPosition = position;
    }

    void CacheButtonHighlights()
    {
        if (pauseHighlight == null && pauseButton != null)
            pauseHighlight = pauseButton.GetComponent<Image>();
        if (playHighlight == null && playButton != null)
            playHighlight = playButton.GetComponent<Image>();
        if (fastHighlight == null && fastForwardButton != null)
            fastHighlight = fastForwardButton.GetComponent<Image>();
    }

    void ConfigureFastForwardButtonGlyph()
    {
        if (fastForwardButton == null) return;
        Transform oldIcon = fastForwardButton.transform.Find("KenneyIcon");
        if (oldIcon != null) oldIcon.gameObject.SetActive(false);
        TextMeshProUGUI label = fastForwardButton.GetComponentInChildren<TextMeshProUGUI>(true);
        if (label == null)
        {
            GameObject labelObject = new GameObject("Text", typeof(RectTransform));
            labelObject.transform.SetParent(fastForwardButton.transform, false);
            label = labelObject.AddComponent<TextMeshProUGUI>();
            RectTransform rect = label.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            if (TMP_Settings.defaultFontAsset != null)
                label.font = TMP_Settings.defaultFontAsset;
        }
        label.gameObject.SetActive(true);
        label.enabled = true;
        float rate = timeManager != null ? timeManager.SelectedFastForwardRate : 2f;
        label.text = rate >= 10f ? ">>>" : ">>";
        label.fontSize = 15f;
        label.fontStyle = FontStyles.Bold;
        label.enableWordWrapping = false;
        label.alignment = TextAlignmentOptions.Center;
    }

    T FindComponentByNames<T>(params string[] names) where T : Component
    {
        foreach (var name in names)
        {
            var t = transform.Find(name);
            if (t != null)
            {
                var direct = t.GetComponent<T>();
                if (direct != null) return direct;
                direct = t.GetComponentInChildren<T>(true);
                if (direct != null) return direct;
            }
        }

        foreach (var name in names)
        {
            foreach (var comp in GetComponentsInChildren<T>(true))
            {
                if (comp != null && comp.gameObject.name == name)
                    return comp;
            }
        }

        return null;
    }

    void WireButtons()
    {
        if (pauseButton != null)
        {
            pauseButton.onClick.RemoveAllListeners();
            pauseButton.onClick.AddListener(() =>
            {
                Sfx.Play(SfxId.UiClick);
                if (timeManager != null)
                {
                    timeManager.SetSpeed(GameTimeManager.SpeedMode.Paused);
                    OnboardingTutorial.NotifyTutorialPauseButtonClicked();
                }
            });
        }

        if (playButton != null)
        {
            playButton.onClick.RemoveAllListeners();
            playButton.onClick.AddListener(() =>
            {
                Sfx.Play(SfxId.UiClick);
                if (timeManager != null && timeManager.IsShiftOver)
                {
                    if (EndOfDaySummaryUI.Instance != null)
                    {
                        if (EndOfDaySummaryUI.Instance.IsVisible)
                            EndOfDaySummaryUI.Instance.ContinueToNextDay();
                        else
                            EndOfDaySummaryUI.Instance.Show();
                    }
                    else
                        timeManager.StartNextDay();
                }
                else
                {
                    if (timeManager != null)
                    {
                        timeManager.SetSpeed(GameTimeManager.SpeedMode.Play);
                        OnboardingTutorial.NotifyTutorialPlayButtonClicked();
                    }
                }
            });
        }

        if (fastForwardButton != null)
        {
            fastForwardButton.onClick.RemoveAllListeners();
            fastForwardButton.onClick.AddListener(() =>
            {
                Sfx.Play(SfxId.UiClick);
                if (timeManager != null)
                {
                    timeManager.SetSpeed(GameTimeManager.SpeedMode.FastForward);
                    OnboardingTutorial.NotifyTutorialTimeControlArrowClicked(rateSelector: false);
                    OnboardingTutorial.NotifyTutorialFastForwardButtonClicked();
                }
            });
        }

        if (fastForwardRateButton != null)
        {
            fastForwardRateButton.onClick.RemoveAllListeners();
            fastForwardRateButton.onClick.AddListener(() =>
            {
                Sfx.Play(SfxId.UiClick);
                timeManager?.CycleFastForwardRate();
                OnboardingTutorial.NotifyTutorialTimeControlArrowClicked(rateSelector: true);
                OnboardingTutorial.NotifyTutorialFastForwardButtonClicked();
                OnboardingTutorial.NotifyTutorialFastForwardRateSelected();
                Refresh();
            });
        }
    }

    void Refresh()
    {
        if (timeManager == null) return;

        int minute = Mathf.FloorToInt(timeManager.CurrentMinutes);
        bool tutorial = OnboardingTutorial.BlocksProgression;
        if (displayStateValid && displayedDay == timeManager.CurrentDay
            && displayedMinute == minute && displayedSpeed == timeManager.CurrentSpeed
            && displayedSelectedRate == timeManager.SelectedFastForwardRate
            && displayedActiveRate == timeManager.CurrentFastForwardRate
            && displayedSuperFastRate == timeManager.superFastTimeScale
            && displayedShiftOver == timeManager.IsShiftOver && displayedTutorial == tutorial)
            return;

        // The clock event fires each simulation frame. Only format text and
        // touch the HUD when a displayed value has actually changed.
        displayStateValid = true;
        displayedDay = timeManager.CurrentDay;
        displayedMinute = minute;
        displayedSpeed = timeManager.CurrentSpeed;
        displayedSelectedRate = timeManager.SelectedFastForwardRate;
        displayedActiveRate = timeManager.CurrentFastForwardRate;
        displayedSuperFastRate = timeManager.superFastTimeScale;
        displayedShiftOver = timeManager.IsShiftOver;
        displayedTutorial = tutorial;

        if (dayText != null)
            dayText.text = timeManager.GetDayText();

        ApplyClockText();

        SetHighlight(pauseHighlight, timeManager.CurrentSpeed == GameTimeManager.SpeedMode.Paused);
        SetHighlight(playHighlight, timeManager.CurrentSpeed == GameTimeManager.SpeedMode.Play && !timeManager.IsShiftOver);
        SetHighlight(fastHighlight, timeManager.CurrentSpeed == GameTimeManager.SpeedMode.FastForward);
        SetHighlight(fastForwardRateHighlight, false);

        if (playButton != null)
        {
            var label = playButton.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
                label.text = timeManager.IsShiftOver ? "Next" : ">";
        }

        if (fastForwardRateButton != null)
        {
            TextMeshProUGUI label = fastForwardRateButton.GetComponentInChildren<TextMeshProUGUI>(true);
            if (label != null)
            {
                label.text = timeManager.SelectedFastForwardRate.ToString("0.##") + "x";
                label.fontSize = 13f;
            }
            fastForwardRateButton.interactable = !timeManager.IsShiftOver;
        }
        ConfigureFastForwardButtonGlyph();
    }

    void ApplyClockText()
    {
        if (timeManager == null) return;

        if (clockText != null)
        {
            clockText.enableWordWrapping = false;
            clockText.overflowMode = TextOverflowModes.Truncate;
            clockText.text = timeManager.GetClockText();
            clockText.color = Color.white;
        }

        if (rushText != null)
            rushText.gameObject.SetActive(false);
    }

    void TuneTimeRow()
    {
        var row = transform.Find("Row");
        if (row != null)
        {
            var hlg = row.GetComponent<HorizontalLayoutGroup>();
            if (hlg != null)
                hlg.enabled = false;
        }

        if (dayText != null)
        {
            var le = dayText.GetComponent<LayoutElement>() ?? dayText.gameObject.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            le.minWidth = 68f;
            le.preferredWidth = 68f;
            le.flexibleWidth = 0f;
            dayText.fontSize = 14f;
            PositionStackedTimeLabel(dayText.rectTransform, 0f, 9f, 76f, 16f);
        }
        if (clockText != null)
        {
            var le = clockText.GetComponent<LayoutElement>() ?? clockText.gameObject.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            le.minWidth = 110f;
            le.preferredWidth = 118f;
            le.flexibleWidth = 0f;
            PositionStackedTimeLabel(clockText.rectTransform, 0f, -9f, 118f, 22f);
            clockText.enableAutoSizing = true;
            clockText.fontSizeMin = 16;
            clockText.fontSizeMax = 20;
            clockText.enableWordWrapping = false;
            clockText.overflowMode = TextOverflowModes.Truncate;
        }
        if (rushText != null)
            rushText.gameObject.SetActive(false);
    }

    static void PositionStackedTimeLabel(RectTransform label, float centerX, float centerY,
        float width, float height)
    {
        if (label == null) return;
        label.anchorMin = new Vector2(0.5f, 0.5f);
        label.anchorMax = new Vector2(0.5f, 0.5f);
        label.pivot = new Vector2(0.5f, 0.5f);
        label.anchoredPosition = new Vector2(centerX, centerY);
        label.sizeDelta = new Vector2(width, height);
    }

    void RemoveSpeedMultiplierLabel(Transform speedStrip)
    {
        if (speedMultiplierText != null)
        {
            GameObject oldLabel = speedMultiplierText.gameObject;
            speedMultiplierText = null;
            Destroy(oldLabel);
        }
        if (speedStrip == null) return;

        Transform staleLabel = speedStrip.Find("SpeedMultiplierText");
        if (staleLabel != null)
            Destroy(staleLabel.gameObject);
    }

    static void SetHighlight(Image img, bool on)
    {
        if (img == null) return;
        img.color = on
            ? new Color(0.35f, 0.55f, 0.42f, 1f)
            : new Color(0.22f, 0.24f, 0.3f, 1f);
    }

    static TextMeshProUGUI CreateLabel(Transform parent, string objectName, string text, float size, float width)
    {
        var go = new GameObject(objectName, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var le = go.AddComponent<LayoutElement>();
        le.minWidth = width;
        le.preferredWidth = width;
        var tmp = go.AddComponent<TextMeshProUGUI>();
        tmp.text = text;
        tmp.fontSize = size;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = Color.white;
        tmp.raycastTarget = false;
        tmp.overflowMode = TextOverflowModes.Truncate;
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        return tmp;
    }

    static Button CreateSpeedButton(Transform parent, string objectName, string label, out Image highlight)
    {
        var go = new GameObject(objectName, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        highlight = go.AddComponent<Image>();
        highlight.color = new Color(0.22f, 0.24f, 0.3f, 1f);
        var btn = go.AddComponent<Button>();
        var le = go.AddComponent<LayoutElement>();
        le.minWidth = 44f;
        le.preferredWidth = 44f;
        le.minHeight = 32f;
        le.preferredHeight = 32f;
        le.flexibleWidth = 0f;

        var textGo = new GameObject("Text", typeof(RectTransform));
        textGo.transform.SetParent(go.transform, false);
        var tmp = textGo.AddComponent<TextMeshProUGUI>();
        tmp.text = label;
        tmp.fontSize = 18;
        tmp.fontStyle = FontStyles.Bold;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = Color.white;
        tmp.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        var tr = (RectTransform)textGo.transform;
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = Vector2.zero;
        tr.offsetMax = Vector2.zero;
        return btn;
    }
}
