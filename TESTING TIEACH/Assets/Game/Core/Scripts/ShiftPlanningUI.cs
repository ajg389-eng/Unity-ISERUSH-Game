using System.Collections;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Handles pre-shift menu planning, presents the active plan, and measures
/// station constraints for the end-of-day review.
/// </summary>
public sealed class ShiftPlanningUI : MonoBehaviour
{
    internal const string PauseSource = "ShiftPlanning";
    const float LiveRefreshSeconds = 1f;
    const float DemandHeaderFontSize = 15f;
    const float DemandHeaderHeight = 36f;
    const float DemandRateColumnWidth = 74f;
    const float PredictedRateColumnWidth = 98f;
    const float ShiftTotalColumnWidth = 62f;
    const float DemandItemNameColumnWidth = 170f;
    const float LivePanelWidth = 520f;
    const float CompactLivePanelWidth = 360f;

    [System.Serializable]
    public sealed class ShiftResult
    {
        public string itemName;
        public float targetRate;
        public float deliveredRate;
        public int ordersServed;
        public float averageWait;
    }

    [System.Serializable]
    public sealed class OptimizationResult
    {
        public string itemName;
        public float baselineDemand, baselinePrediction, demand, prediction;
        public int delivered;
    }

    [System.Serializable]
    public sealed class OptimizationTrial
    {
        public int day;
        public string originalSetup;
        public bool compared, readyToStart, started, completed;
        public int baselineIngredientShortage, ingredientShortage;
        public float shiftMinutes;
        public List<OptimizationResult> products = new List<OptimizationResult>();
    }

    [System.Serializable]
    public sealed class SavedState
    {
        public string selectedGoalItemName;
        public ShiftResult latestShift;
        public ShiftResult previousShift;
        public OptimizationTrial optimizationTrial;
        public List<StationBaselineRecord> stationBaselines = new List<StationBaselineRecord>();
    }

    [System.Serializable]
    public sealed class StationBaselineRecord
    {
        public string stationGuid;
        public float working;
        public float starved;
        public float blocked;
        public float idle;
    }

    struct StationSnapshot
    {
        public float working;
        public float starved;
        public float blocked;
        public float idle;
    }

    sealed class StationIssue
    {
        public StationNode node;
        public float lostSeconds;
        public float share;
        public bool blocked;
    }

    sealed class DemandRow
    {
        public GameObject root;
        public ItemDefinition item;
        public Toggle menuEnabledToggle;
        public RawImage preview;
        public Image pickupDemandMetCheck;
        public TextMeshProUGUI itemName;
        public TextMeshProUGUI rate;
        public TextMeshProUGUI predictedRate;
        public TextMeshProUGUI shiftTotal;
        public Button menuToggle;
        public TextMeshProUGUI menuToggleLabel;
    }

    sealed class SupplyPlanRow
    {
        public GameObject root;
        public TextMeshProUGUI itemName;
        public TextMeshProUGUI need;
        public TextMeshProUGUI needPerMinute;
        public TextMeshProUGUI stock;
        public TextMeshProUGUI rate;
        public TextMeshProUGUI projected;
    }

    public static ShiftPlanningUI Instance { get; private set; }
    public static bool IsPlanning => Instance != null
        && Instance.preShiftPlanningActive
        && (Instance.timeManager == null || !Instance.timeManager.IsShiftOver);
    static SavedState pendingRestoreState;
    static bool hasPendingRestoreState;
    static bool pendingRestoreHasIdleBaseline = true;
    OptimizationTrial optimizationTrial;

    internal OptimizationTrial CurrentOptimizationTrial => optimizationTrial != null
        && optimizationTrial.day == GameTimeManager.Instance?.CurrentDay ? optimizationTrial : null;

    internal void ResetOptimizationTrial() => optimizationTrial = null;

    readonly Dictionary<string, StationSnapshot> stationBaseline =
        new Dictionary<string, StationSnapshot>(System.StringComparer.Ordinal);
    readonly List<ItemDefinition> goalItems = new List<ItemDefinition>();
    readonly List<DemandRow> demandRows = new List<DemandRow>();
    readonly List<SupplyPlanRow> supplyPlanRows = new List<SupplyPlanRow>();
    GameTimeManager timeManager;
    GameObject panelRoot;
    GameObject planBody;
    GameObject startShiftFooter;
    Button planCollapseButton;
    TextMeshProUGUI planCollapseLabel;
    GameObject livePanelRoot;
    TextMeshProUGUI dayTitle;
    TextMeshProUGUI shiftDurationText;
    GameObject demandHeaderRow;
    LayoutElement demandHeaderLeadingSpacer;
    GameObject demandRowsRoot;
    GameObject supplyPlanRoot;
    TextMeshProUGUI pooledSupplyRateText;
    TextMeshProUGUI pooledSupplySummaryText;
    TextMeshProUGUI supplierUpgradeLabel;
    Button supplierUpgradeButton;
    Button supplierRateIncreaseButton;
    Button supplierRateDecreaseButton;
    GameObject supplyPlanRowsRoot;
    int lastAllocatedSupplyDemandRevision = int.MinValue;
    ScrollRect demandRowsScroll;
    TextMeshProUGUI demandEmptyText;
    LayoutElement demandRowsLayout;
    TextMeshProUGUI liveItemRatesText;
    TextMeshProUGUI liveStatsText;
    TextMeshProUGUI liveDiagnosisText;
    TextMeshProUGUI liveCollapseLabel;
    Button startShiftButton;
    Button editMenuButton;
    TextMeshProUGUI editMenuLabel;
    TextMeshProUGUI planIntro;
    TextMeshProUGUI shiftTotalHeader;
    bool editingMenu;
    GameObject startShiftWarningOverlay;
    TextMeshProUGUI startShiftWarningDetails;
    RectTransform startShiftWarningCardRect;
    Button startShiftAnywayButton;
    ItemDefinition selectedGoalItem;
    string selectedGoalItemName;
    StationNode diagnosedStation;
    ShiftResult latestShift;
    ShiftResult previousShift;
    bool initialized;
    bool planHiddenForStationPopup;
    bool planCondensedForOverlay;
    bool planCollapsedByPlayer;
    bool planCollapsedForTutorial;
    bool planCollapsedForGus;
    bool planExpandedDuringGusDialogue;
    internal bool IsPlanCompact => planCondensedForOverlay || planCollapsedByPlayer
        || planCollapsedForTutorial || IsPlanCollapsedForGus;
    internal bool IsPlanCollapsedForGus => planCollapsedForGus && !planExpandedDuringGusDialogue;

    internal void SetGusDialogueCentered(bool centered)
    {
        if (planCollapsedForGus == centered) return;
        planCollapsedForGus = centered;
        planExpandedDuringGusDialogue = false;
        ApplyPlanPresentation();
    }
    bool preShiftPlanningActive;
    bool livePanelCollapsed;
    bool? resumeShiftAfterLoad;
    bool hasSavedStationBaseline;
    float nextLiveRefreshTime;
    int lastPlanDemandRevision = int.MinValue;

    public Button TutorialAddMenuItemButton => editMenuButton;
    public Button TutorialStartShiftButton => startShiftWarningOverlay != null
        && startShiftWarningOverlay.activeInHierarchy && startShiftAnywayButton != null
            ? startShiftAnywayButton : startShiftButton;
    public bool IsMenuItemPickerOpen => editingMenu && panelRoot != null && panelRoot.activeInHierarchy;
    public RectTransform TutorialPlanningCard => panelRoot != null ? panelRoot.transform as RectTransform : null;
    public RectTransform TutorialPlanningWarning => startShiftWarningOverlay != null
        ? startShiftWarningOverlay.transform as RectTransform : null;

    public bool IsTutorialPlanningControl(Button button)
    {
        if (button == null) return false;
        return IsWithinTutorialPanel(button.transform, panelRoot)
            || IsWithinTutorialPanel(button.transform, startShiftWarningOverlay)
            || IsWithinTutorialPanel(button.transform, livePanelRoot);
    }

    static bool IsWithinTutorialPanel(Transform target, GameObject panel)
    {
        return target != null && panel != null
            && (target == panel.transform || target.IsChildOf(panel.transform));
    }

    public Button TutorialMenuItemButton(ItemDefinition item)
    {
        return IsMenuItemPickerOpen && item != null
            ? demandRows.Find(row => row.item == item)?.menuToggle : null;
    }

    public void FocusPlanningCard()
    {
        if (panelRoot == null || !IsPlanning) return;
        planHiddenForStationPopup = false;
        ShowAndFitPlanningPanel();
    }

    internal void StartShiftFromMilestoneIntro()
    {
        if (!IsPlanning) return;
        planCollapsedByPlayer = false;
        ApplyPlanPresentation();
        FocusPlanningCard();
        StartShift();
    }

    public Component TutorialSupplierRateTarget => supplierRateIncreaseButton != null
        && supplierRateIncreaseButton.interactable ? supplierRateIncreaseButton : null;
    public Component TutorialStartShiftTarget => startShiftButton;

    public void ResumeTutorialPracticeShift(bool showLivePanel = true)
    {
        preShiftPlanningActive = false;
        planHiddenForStationPopup = false;
        if (panelRoot != null) panelRoot.SetActive(false);
        if (showLivePanel) ShowLivePanel();
        EnsureMainHudNavigation();
        if (resumeShiftAfterLoad != true)
            timeManager?.ReleaseExternalPause(PauseSource);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (FindFirstObjectByType<ShiftPlanningUI>() != null) return;
        new GameObject("ShiftPlanningUI").AddComponent<ShiftPlanningUI>();
    }

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        if (hasPendingRestoreState)
            ApplySaveState(pendingRestoreState, pendingRestoreHasIdleBaseline);
    }

    void Start()
    {
        StartCoroutine(InitializeWhenGameplayIsReady());
    }

    void OnDestroy()
    {
        if (timeManager != null)
            timeManager.OnDayStarted -= HandleDayStarted;
        if (timeManager != null)
            timeManager.OnShiftEnding -= RecordShiftCompletion;
        if (timeManager != null)
            timeManager.ReleaseExternalPause(PauseSource);
        if (Instance == this) Instance = null;
    }

    IEnumerator InitializeWhenGameplayIsReady()
    {
        while (GameTimeManager.Instance == null)
            yield return null;

        timeManager = GameTimeManager.Instance;
        timeManager.OnDayStarted += HandleDayStarted;
        timeManager.OnShiftEnding += RecordShiftCompletion;

        // Wait until the title or intro leaves the gameplay HUD available.
        while (TitleScreenController.IsTitleScreenActive
            || (OnboardingTutorial.BlocksProgression && !OnboardingTutorial.IsActive))
            yield return null;

        initialized = true;
        if (resumeShiftAfterLoad == true)
            ShowLoadedShift();
        else if (IsAtShiftStart())
            ShowPlanningCard();
        else
        {
            if (!hasSavedStationBaseline)
                CaptureStationBaseline();
            ShowLivePanel();
        }
    }

    void Update()
    {
        if (initialized && resumeShiftAfterLoad == true && !TitleScreenController.IsTitleScreenActive
            && (!OnboardingTutorial.BlocksProgression || OnboardingTutorial.IsActive))
            ShowLoadedShift();
        else if (initialized && resumeShiftAfterLoad == false)
            ShowPlanningCard();

        RefreshPlanOverlayPresentation();

        if (panelRoot != null && preShiftPlanningActive && !planHiddenForStationPopup)
        {
            // Once Gus introduces the plan, keep it visible throughout setup.
            bool showPlan = !ShouldHidePlanForProgress()
                && (!OnboardingTutorial.IsActive || OnboardingTutorial.ShouldShowPlanCardDuringTutorial);
            if (panelRoot.activeSelf != showPlan)
            {
                if (showPlan)
                    ShowAndFitPlanningPanel();
                else
                    panelRoot.SetActive(false);
            }
        }

        if (startShiftButton != null)
        {
            CustomerOrderConfig menu = ResolveOrderConfig();
            startShiftButton.interactable = OnboardingTutorial.CanStartShiftFromPlan
                && menu != null && (menu.HasEnabledItems || !OnboardingTutorial.IsActive);
        }
        if (Time.unscaledTime < nextLiveRefreshTime) return;
        nextLiveRefreshTime = Time.unscaledTime + LiveRefreshSeconds;
        if (panelRoot != null && panelRoot.activeSelf)
        {
            CustomerOrderConfig planConfig = ResolveOrderConfig();
            int revision = planConfig != null ? planConfig.DemandScheduleRevision : -1;
            if (revision != lastPlanDemandRevision)
                RefreshPlan();
            else if (shiftDurationText != null)
                shiftDurationText.text = GetShiftDurationSummary();
            RefreshSupplyPlan();
            RefreshPredictedOutputRates();
        }
        if (livePanelRoot != null && livePanelRoot.activeSelf)
            RefreshLivePanel();
    }

    bool IsAtShiftStart()
    {
        if (timeManager == null || timeManager.IsShiftOver) return false;
        return Mathf.Abs(timeManager.CurrentMinutes - timeManager.dayStartHour * 60f) < 0.5f;
    }

    void HandleDayStarted()
    {
        if (!initialized || TitleScreenController.IsTitleScreenActive || OnboardingTutorial.BlocksProgression)
            return;
        lastAllocatedSupplyDemandRevision = int.MinValue;
        CaptureStationBaseline();
        ShowPlanningCard();
    }

    void ShowPlanningCard()
    {
        if (timeManager == null || timeManager.IsShiftOver
            || TitleScreenController.IsTitleScreenActive
            || (OnboardingTutorial.BlocksProgression && !OnboardingTutorial.IsActive))
            return;

        EnsurePanel();
        if (panelRoot == null) return;
        resumeShiftAfterLoad = null;
        EnsureMainHudNavigation();
        if (livePanelRoot != null) livePanelRoot.SetActive(false);
        RefreshPlan();
        ResetWorkersForPlanning();
        // Keep the planning phase active even if another UI panel temporarily
        // hides the card. Station movement remains available until Start Shift.
        preShiftPlanningActive = true;
        bool showPlanCard = !ShouldHidePlanForProgress()
            && (!OnboardingTutorial.IsActive || OnboardingTutorial.ShouldShowPlanCardDuringTutorial);
        if (showPlanCard)
            ShowAndFitPlanningPanel();
        else
            panelRoot.SetActive(false);
        ManagementModeController management = ManagementModeController.Instance;
        if (management != null && management.HasOpenStationPanel)
            SetStationPopupOpen(true);
        CaptureStationBaseline();
        timeManager.RequestExternalPause(PauseSource);
        if (showPlanCard)
            Sfx.Play(SfxId.UiOpen);
    }

    internal static void PrepareShiftAfterLoad(GameTimeManager clock, bool resume = false)
    {
        if (clock == null) return;
        clock.RequestExternalPause(PauseSource);
        ShiftPlanningUI planning = Instance;
        if (planning == null) return;

        planning.timeManager = clock;
        planning.resumeShiftAfterLoad = resume;
        planning.editingMenu = false;
        planning.planHiddenForStationPopup = false;
        planning.preShiftPlanningActive = false;
        if (planning.livePanelRoot != null) planning.livePanelRoot.SetActive(false);
    }

    void ShowLoadedShift()
    {
        resumeShiftAfterLoad = null;
        ResumeTutorialPracticeShift();
    }

    void ShowAndFitPlanningPanel()
    {
        if (panelRoot == null) return;
        if (ShouldHidePlanForProgress())
        {
            panelRoot.SetActive(false);
            return;
        }
        panelRoot.SetActive(true);
        panelRoot.transform.SetAsLastSibling();
        RefreshPlanOverlayPresentation();

        // RefreshPlan can run while the card is inactive during save restore.
        // Unity skips layout for inactive hierarchies, so rebuild after activation
        // before the first visible frame to keep the footer clear of menu rows.
        Canvas.ForceUpdateCanvases();
        FitPlanPanel();
        Canvas.ForceUpdateCanvases();
    }

    bool ShouldHidePlanForProgress()
    {
        return (startShiftWarningOverlay != null && startShiftWarningOverlay.activeInHierarchy)
            || (MissionListUI.Instance != null && MissionListUI.Instance.IsOpen)
            || MilestoneUnlockPopupUI.ActivePanelRect != null;
    }

    void RefreshPlanOverlayPresentation()
    {
        if (panelRoot == null || dayTitle == null) return;
        if (!OnboardingTutorial.HasVisibleGusDialogue)
            SetGusDialogueCentered(false);
        bool analyticsOpen = AnalyticsPopupUI.IsOpen;
        bool recipesOpen = IngredientsOrderUI.IsRecipeOverlayOpen;
        bool shouldCondense = panelRoot.activeSelf && preShiftPlanningActive
            && (analyticsOpen || recipesOpen);
        bool forceCollapse = OnboardingTutorial.IsLayoutImprovementLesson;
        if (shouldCondense == planCondensedForOverlay && forceCollapse == planCollapsedForTutorial) return;

        planCondensedForOverlay = shouldCondense;
        planCollapsedForTutorial = forceCollapse;
        ApplyPlanPresentation();
    }

    void ApplyPlanPresentation()
    {
        planBody.SetActive(!IsPlanCompact);
        startShiftFooter.SetActive(!IsPlanCompact);
        startShiftButton.gameObject.SetActive(!IsPlanCompact);
        planCollapseButton.gameObject.SetActive(!planCondensedForOverlay && !planCollapsedForTutorial);
        planCollapseLabel.text = IsPlanCompact ? "Expand" : "Collapse";
        dayTitle.alignment = IsPlanCompact ? TextAlignmentOptions.Center : TextAlignmentOptions.Left;
        var rect = (RectTransform)panelRoot.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(planCondensedForOverlay ? 0.5f : 1f, 0f);
        rect.anchoredPosition = new Vector2(planCondensedForOverlay ? 0f : -20f, 20f);
        FitPlanPanel();
    }

    public static void ReturnToPlanPhaseAfterTutorial()
    {
        ShiftPlanningUI planning = Instance != null
            ? Instance
            : FindFirstObjectByType<ShiftPlanningUI>(FindObjectsInactive.Include);
        GameTimeManager clock = GameTimeManager.Instance;
        if (clock != null)
            clock.ResetDayClock();
        if (planning == null)
            return;

        planning.timeManager = clock != null ? clock : planning.timeManager;
        planning.planHiddenForStationPopup = false;
        planning.ShowPlanningCard();
    }

    internal static void RestartPlanningForDebugJump()
    {
        if (Instance != null)
        {
            Instance.startShiftWarningOverlay?.SetActive(false);
            Instance.planCollapsedByPlayer = false;
            Instance.editingMenu = false;
            if (Instance.panelRoot != null)
                Instance.ApplyPlanPresentation();
        }
        ReturnToPlanPhaseAfterTutorial();
    }

    /// <summary>Restores the HUD and, when interrupted, the active Plan phase after a Gus cutscene.</summary>
    public static void RestoreAfterGusCutscene(bool returnToPlan)
    {
        ShiftPlanningUI planning = Instance != null
            ? Instance
            : FindFirstObjectByType<ShiftPlanningUI>(FindObjectsInactive.Include);
        if (planning == null)
        {
            MainHudTabs fallbackTabs = MainHudTabs.EnsureInScene();
            if (fallbackTabs != null)
                fallbackTabs.RestoreNavigation();
            return;
        }

        if (returnToPlan)
        {
            planning.timeManager = GameTimeManager.Instance != null
                ? GameTimeManager.Instance : planning.timeManager;
            planning.planHiddenForStationPopup = false;
            planning.ShowPlanningCard();
        }
        else
        {
            planning.EnsureMainHudNavigation();
        }
    }

    void EnsureMainHudNavigation()
    {
        MainHudTabs tabs = FindFirstObjectByType<MainHudTabs>(FindObjectsInactive.Include);
        if (tabs == null)
        {
            Canvas canvas = ResolvePlayerUICanvas();
            if (canvas != null)
                tabs = MainHudTabs.CreateInCanvas(canvas.transform);
        }

        if (tabs == null) return;
        tabs.RestoreNavigation();
        tabs.transform.SetAsLastSibling();
    }

    void EnsurePanel()
    {
        if (panelRoot != null)
        {
            EnsureLivePanel(ResolvePlayerUICanvas());
            return;
        }

        Canvas canvas = ResolvePlayerUICanvas();
        if (canvas == null) return;

        panelRoot = new GameObject("ShiftPlanCard", typeof(RectTransform), typeof(Image), typeof(Outline),
            typeof(VerticalLayoutGroup));
        panelRoot.transform.SetParent(canvas.transform, false);
        RectTransform rootRect = (RectTransform)panelRoot.transform;
        rootRect.anchorMin = new Vector2(1f, 0f);
        rootRect.anchorMax = new Vector2(1f, 0f);
        rootRect.pivot = new Vector2(1f, 0f);
        rootRect.anchoredPosition = new Vector2(-20f, 20f);
        rootRect.sizeDelta = new Vector2(520f, 400f);

        Image background = panelRoot.GetComponent<Image>();
        background.color = new Color(GameUITheme.Panel.r, GameUITheme.Panel.g,
            GameUITheme.Panel.b, 0.985f);
        // The card stays visible while the player opens Build and Staff. Only
        // its buttons catch clicks, so planning remains possible underneath it.
        background.raycastTarget = false;

        // A muted gold edge separates the charcoal planning card from the scene
        // without competing with the green primary action.
        Outline border = panelRoot.GetComponent<Outline>();
        border.effectColor = new Color(GameUITheme.Accent.r, GameUITheme.Accent.g,
            GameUITheme.Accent.b, 0.72f);
        border.effectDistance = new Vector2(2f, -2f);
        border.useGraphicAlpha = false;

        VerticalLayoutGroup layout = panelRoot.GetComponent<VerticalLayoutGroup>();
        // Keep the final action clear of the card edge even when the menu list
        // or wrapped summary changes height.
        layout.padding = new RectOffset(18, 18, 16, 18);
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        Transform header = CreatePanelHeader(panelRoot.transform, "PlanHeader");
        dayTitle = CreateText(header, "DayTitle", "SHIFT PLAN", 26f,
            FontStyles.Bold, 32f, GameUITheme.Accent);
        dayTitle.GetComponent<LayoutElement>().flexibleWidth = 1f;
        planCollapseButton = CreateCollapseButton(header, "ToggleShiftPlan");
        planCollapseLabel = planCollapseButton.GetComponentInChildren<TextMeshProUGUI>();
        planCollapseButton.onClick.AddListener(() =>
        {
            if (OnboardingTutorial.IsLayoutImprovementLesson) return;
            planCollapsedByPlayer = !IsPlanCompact;
            planExpandedDuringGusDialogue = planCollapsedForGus && !planCollapsedByPlayer;
            ApplyPlanPresentation();
        });

        planBody = new GameObject("PlanDetails", typeof(RectTransform), typeof(VerticalLayoutGroup));
        planBody.transform.SetParent(panelRoot.transform, false);
        VerticalLayoutGroup bodyLayout = planBody.GetComponent<VerticalLayoutGroup>();
        bodyLayout.spacing = layout.spacing;
        bodyLayout.childControlWidth = bodyLayout.childControlHeight = true;
        bodyLayout.childForceExpandHeight = false;
        planIntro = CreateText(planBody.transform, "Intro",
            "Review demand and tune the kitchen before starting the shift.",
            14f, FontStyles.Normal, 28f, GameUITheme.TextPrimary);
        planIntro.textWrappingMode = TextWrappingModes.Normal;

        shiftDurationText = CreateText(planBody.transform, "ShiftDuration",
            "ARRIVALS 10:00 AM-10:00 PM | CLOSE 10:30 PM\n12.5 MINUTES AT 1x  |  SHIFT COST $0",
            16f, FontStyles.Bold, 44f, Color.white);

        CreateText(planBody.transform, "DemandHeading", "MENU", 18f,
            FontStyles.Bold, 25f, GameUITheme.Accent);
        editMenuButton = CreateCompactButton(planBody.transform, "EditMenu", "Edit Menu",
            34f, 15f, HudTabColors.Strip);
        editMenuLabel = editMenuButton.GetComponentInChildren<TextMeshProUGUI>();
        editMenuButton.onClick.AddListener(() =>
        {
            editingMenu = !editingMenu;
            RefreshPlan();
            demandRowsScroll.verticalNormalizedPosition = 1f;
        });
        demandHeaderRow = CreateDemandHeader(planBody.transform);
        demandEmptyText = CreateText(planBody.transform, "DemandEmptyMessage", "Loading demand...", 14f,
            FontStyles.Normal, 32f, GameUITheme.TextPrimary);
        demandEmptyText.textWrappingMode = TextWrappingModes.Normal;
        demandEmptyText.gameObject.SetActive(false);
        demandRowsRoot = CreateDemandRowsRoot(planBody.transform);
        EnsureDemandRowCapacity(4);
        BuildSupplyPlanSection(planBody.transform);

        // Reserve a footer in the vertical layout while positioning the action
        // against the card bottom. The button therefore stays put as menu rows grow.
        startShiftFooter = new GameObject("StartShiftFooterSpace", typeof(RectTransform),
            typeof(LayoutElement));
        startShiftFooter.transform.SetParent(panelRoot.transform, false);
        LayoutElement footerSize = startShiftFooter.GetComponent<LayoutElement>();
        footerSize.minHeight = footerSize.preferredHeight = 54f;
        startShiftButton = CreateButton(panelRoot.transform, "StartShiftButton", "START SHIFT");
        LayoutElement startShiftLayout = startShiftButton.GetComponent<LayoutElement>();
        startShiftLayout.ignoreLayout = true;
        RectTransform startShiftRect = (RectTransform)startShiftButton.transform;
        startShiftRect.anchorMin = new Vector2(0f, 0f);
        startShiftRect.anchorMax = new Vector2(1f, 0f);
        startShiftRect.pivot = new Vector2(0.5f, 0f);
        startShiftRect.offsetMin = new Vector2(18f, 18f);
        startShiftRect.offsetMax = new Vector2(-18f, 66f);
        startShiftButton.onClick.AddListener(StartShift);
        panelRoot.SetActive(false);
        EnsureLivePanel(canvas);
        EnsureStartShiftWarningDialog(canvas);
        FitPlanPanel();
    }

    void EnsureStartShiftWarningDialog(Canvas canvas)
    {
        if (startShiftWarningOverlay != null || canvas == null) return;

        startShiftWarningOverlay = new GameObject("StartShiftWarningOverlay",
            typeof(RectTransform), typeof(Image));
        startShiftWarningOverlay.transform.SetParent(canvas.transform, false);
        RectTransform overlayRect = (RectTransform)startShiftWarningOverlay.transform;
        overlayRect.anchorMin = Vector2.zero;
        overlayRect.anchorMax = Vector2.one;
        overlayRect.offsetMin = Vector2.zero;
        overlayRect.offsetMax = Vector2.zero;

        Image overlayImage = startShiftWarningOverlay.GetComponent<Image>();
        overlayImage.color = new Color(0f, 0f, 0f, 0.72f);
        overlayImage.raycastTarget = true;

        GameObject card = new GameObject("WarningCard",
            typeof(RectTransform), typeof(Image), typeof(Outline), typeof(VerticalLayoutGroup));
        card.transform.SetParent(startShiftWarningOverlay.transform, false);
        startShiftWarningCardRect = (RectTransform)card.transform;
        startShiftWarningCardRect.anchorMin = new Vector2(0.5f, 0.5f);
        startShiftWarningCardRect.anchorMax = new Vector2(0.5f, 0.5f);
        startShiftWarningCardRect.pivot = new Vector2(0.5f, 0.5f);
        startShiftWarningCardRect.sizeDelta = new Vector2(620f, 500f);
        Image cardImage = card.GetComponent<Image>();
        cardImage.color = GameUITheme.Panel;
        cardImage.raycastTarget = true;
        Outline border = card.GetComponent<Outline>();
        border.effectColor = GameUITheme.Accent;
        border.effectDistance = new Vector2(2f, -2f);
        border.useGraphicAlpha = false;

        VerticalLayoutGroup cardLayout = card.GetComponent<VerticalLayoutGroup>();
        cardLayout.padding = new RectOffset(22, 22, 20, 20);
        cardLayout.spacing = 10f;
        cardLayout.childAlignment = TextAnchor.UpperCenter;
        cardLayout.childControlWidth = true;
        cardLayout.childControlHeight = true;
        cardLayout.childForceExpandWidth = true;
        cardLayout.childForceExpandHeight = false;

        TextMeshProUGUI title = CreateText(card.transform, "WarningTitle",
            "SHIFT READINESS WARNING", 23f, FontStyles.Bold, 32f, GameUITheme.Accent);
        title.alignment = TextAlignmentOptions.Center;

        TextMeshProUGUI message = CreateText(card.transform, "WarningMessage",
            "Predicted output is below scheduled demand for one or more menu items. Check each item's demand and predicted rate, then adjust station targets, recipes, workers, or flow links before starting.",
            19f, FontStyles.Normal, 90f, GameUITheme.TextPrimary);
        message.textWrappingMode = TextWrappingModes.Normal;
        message.text = ISEVocabularyHighlighter.Highlight(message.text);
        ISEGlossaryLinkHandler.Attach(message);

        startShiftWarningDetails = CreateText(card.transform, "WarningItemRates",
            string.Empty, 17f, FontStyles.Bold, 100f, GameUITheme.TextPrimary);
        startShiftWarningDetails.textWrappingMode = TextWrappingModes.Normal;
        startShiftWarningDetails.enableAutoSizing = true;
        startShiftWarningDetails.fontSizeMin = 15f;
        startShiftWarningDetails.fontSizeMax = 17f;
        startShiftWarningDetails.alignment = TextAlignmentOptions.MidlineLeft;
        ISEGlossaryLinkHandler.Attach(startShiftWarningDetails);

        GameObject actions = new GameObject("WarningActions", typeof(RectTransform),
            typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        actions.transform.SetParent(card.transform, false);
        LayoutElement actionsSize = actions.GetComponent<LayoutElement>();
        actionsSize.minHeight = actionsSize.preferredHeight = 52f;
        actionsSize.flexibleHeight = 0f;
        HorizontalLayoutGroup actionsLayout = actions.GetComponent<HorizontalLayoutGroup>();
        actionsLayout.spacing = 10f;
        actionsLayout.childAlignment = TextAnchor.MiddleCenter;
        actionsLayout.childControlWidth = true;
        actionsLayout.childControlHeight = true;
        actionsLayout.childForceExpandWidth = true;
        actionsLayout.childForceExpandHeight = false;

        Button reviewButton = CreateCompactButton(actions.transform, "ReviewPlanButton",
            "REVIEW PLAN", 50f, 16f, GameUITheme.Charcoal);
        Button continueButton = CreateCompactButton(actions.transform, "StartAnywayButton",
            "START SHIFT ANYWAY", 50f, 16f, GameUITheme.Positive);
        startShiftAnywayButton = continueButton;
        foreach (Button button in new[] { reviewButton, continueButton })
        {
            LayoutElement buttonSize = button.GetComponent<LayoutElement>();
            buttonSize.minWidth = 0f;
            buttonSize.preferredWidth = 0f;
            buttonSize.flexibleWidth = 1f;
            buttonSize.flexibleHeight = 0f;
        }
        reviewButton.onClick.AddListener(CloseStartShiftWarning);
        continueButton.onClick.AddListener(ConfirmStartShiftAnyway);

        startShiftWarningOverlay.SetActive(false);
    }

    void EnsureLivePanel(Canvas canvas)
    {
        if (livePanelRoot != null || canvas == null) return;

        livePanelRoot = new GameObject("ShiftRunStatus", typeof(RectTransform), typeof(Image),
            typeof(Outline), typeof(VerticalLayoutGroup));
        livePanelRoot.transform.SetParent(canvas.transform, false);
        RectTransform rect = (RectTransform)livePanelRoot.transform;
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = new Vector2(-20f, 20f);
        rect.sizeDelta = new Vector2(LivePanelWidth, 232f);

        Image background = livePanelRoot.GetComponent<Image>();
        background.color = new Color(GameUITheme.PanelSlate.r, GameUITheme.PanelSlate.g,
            GameUITheme.PanelSlate.b, 0.98f);
        background.raycastTarget = false;

        Outline border = livePanelRoot.GetComponent<Outline>();
        border.effectColor = GameUITheme.Accent;
        border.effectDistance = new Vector2(2f, -2f);
        border.useGraphicAlpha = false;

        VerticalLayoutGroup layout = livePanelRoot.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(16, 16, 14, 14);
        layout.spacing = 7f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        Transform header = CreatePanelHeader(livePanelRoot.transform, "RunHeader");
        TextMeshProUGUI heading = CreateText(header, "RunHeading", "SHIFT IN PROGRESS", 19f,
            FontStyles.Bold, 34f, GameUITheme.Accent);
        heading.GetComponent<LayoutElement>().flexibleWidth = 1f;
        Button collapseButton = CreateCollapseButton(header, "ToggleShiftStatus");
        liveCollapseLabel = collapseButton.GetComponentInChildren<TextMeshProUGUI>();
        collapseButton.onClick.AddListener(() => SetLivePanelCollapsed(!livePanelCollapsed));
        liveStatsText = CreateText(livePanelRoot.transform, "KitchenProductionSummary",
            "OUTPUT  0/min     DEMAND  0%\nORDERS  0/min     AVG WAIT  0s", 16f,
            FontStyles.Normal, 48f, GameUITheme.TextPrimary);
        liveStatsText.alignment = TextAlignmentOptions.TopLeft;
        liveStatsText.textWrappingMode = TextWrappingModes.Normal;
        liveItemRatesText = CreateText(livePanelRoot.transform, "ItemProductionRates",
            "PICKUP / MIN  (DELIVERED / DEMAND)\nPreparing...", 15f,
            FontStyles.Normal, 52f, Color.white);
        liveItemRatesText.alignment = TextAlignmentOptions.TopLeft;
        liveItemRatesText.textWrappingMode = TextWrappingModes.Normal;
        liveDiagnosisText = CreateText(livePanelRoot.transform, "LiveDiagnosis", "Checking station activity...", 16f,
            FontStyles.Normal, 48f, GameUITheme.TextPrimary);
        liveDiagnosisText.alignment = TextAlignmentOptions.TopLeft;
        liveDiagnosisText.textWrappingMode = TextWrappingModes.Normal;
        livePanelRoot.SetActive(false);
    }

    GameObject CreateDemandHeader(Transform parent)
    {
        GameObject row = CreateDemandColumnRow(parent, "DemandColumnHeader", DemandHeaderHeight);
        CreateDemandSpacer(row.transform, "PreviewHeaderSpacer", 44f);
        demandHeaderLeadingSpacer = row.transform.GetChild(0).GetComponent<LayoutElement>();
        CreateDemandCell(row.transform, "ItemHeader", "ITEMS TO SERVE", DemandItemNameColumnWidth, false,
            DemandHeaderFontSize, TextAlignmentOptions.MidlineLeft, Color.white);
        CreateDemandCell(row.transform, "RateHeader", "DEMAND\n/MIN", DemandRateColumnWidth, false,
            DemandHeaderFontSize, TextAlignmentOptions.MidlineRight, Color.white);
        CreateDemandCell(row.transform, "PredictedHeader", "PREDICTED\n/MIN", PredictedRateColumnWidth, false,
            DemandHeaderFontSize, TextAlignmentOptions.MidlineRight, Color.white);
        shiftTotalHeader = CreateDemandCell(row.transform, "TotalHeader", "SHIFT\nTOTAL", ShiftTotalColumnWidth, false,
            DemandHeaderFontSize, TextAlignmentOptions.MidlineRight, Color.white);
        return row;
    }

    static void CreateDemandSpacer(Transform parent, string name, float width)
    {
        GameObject spacer = new GameObject(name, typeof(RectTransform), typeof(LayoutElement));
        spacer.transform.SetParent(parent, false);
        LayoutElement size = spacer.GetComponent<LayoutElement>();
        size.minWidth = size.preferredWidth = width;
        size.flexibleWidth = 0f;
    }

    GameObject CreateDemandRowsRoot(Transform parent)
    {
        var viewport = new GameObject("DemandList", typeof(RectTransform), typeof(Image),
            typeof(RectMask2D), typeof(ScrollRect), typeof(LayoutElement));
        viewport.transform.SetParent(parent, false);
        viewport.GetComponent<Image>().color = Color.clear;
        demandRowsLayout = viewport.GetComponent<LayoutElement>();
        demandRowsScroll = viewport.GetComponent<ScrollRect>();
        demandRowsScroll.viewport = (RectTransform)viewport.transform;
        demandRowsScroll.horizontal = false;
        demandRowsScroll.movementType = ScrollRect.MovementType.Clamped;
        demandRowsScroll.scrollSensitivity = 32f;

        GameObject root = new GameObject("DemandRows", typeof(RectTransform),
            typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        root.transform.SetParent(viewport.transform, false);
        var rect = (RectTransform)root.transform;
        rect.anchorMin = Vector2.up;
        rect.anchorMax = Vector2.one;
        rect.pivot = Vector2.up;
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = Vector2.zero;
        root.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        demandRowsScroll.content = rect;

        VerticalLayoutGroup layout = root.GetComponent<VerticalLayoutGroup>();
        layout.spacing = 1f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        return root;
    }

    DemandRow CreateDemandRow(Transform parent, int index)
    {
        GameObject rowRoot = CreateDemandColumnRow(parent, "DemandRow_" + index, 52f);
        var previewFrame = new GameObject("ItemPreviewFrame", typeof(RectTransform), typeof(Image),
            typeof(Outline), typeof(LayoutElement));
        previewFrame.transform.SetParent(rowRoot.transform, false);
        LayoutElement previewSize = previewFrame.GetComponent<LayoutElement>();
        previewSize.minWidth = previewSize.preferredWidth = 44f;
        previewSize.minHeight = previewSize.preferredHeight = 44f;
        Image frameImage = previewFrame.GetComponent<Image>();
        frameImage.color = GameUITheme.Surface;
        frameImage.raycastTarget = true;
        ApplyWhiteButtonOutline(previewFrame.GetComponent<Outline>());
        Button previewButton = previewFrame.AddComponent<Button>();
        previewButton.targetGraphic = frameImage;
        GameUITheme.ApplyButton(previewButton);

        var checkObject = new GameObject("PickupDemandMetCheck", typeof(RectTransform),
            typeof(Image));
        checkObject.transform.SetParent(previewFrame.transform, false);
        RectTransform checkRect = (RectTransform)checkObject.transform;
        checkRect.anchorMin = checkRect.anchorMax = new Vector2(1f, 1f);
        checkRect.pivot = new Vector2(1f, 1f);
        checkRect.anchoredPosition = new Vector2(-1f, -1f);
        checkRect.sizeDelta = new Vector2(18f, 18f);
        Image pickupCheck = checkObject.GetComponent<Image>();
        pickupCheck.sprite = GameIconLibrary.GetSprite(GameIconId.Checkmark);
        pickupCheck.preserveAspect = true;
        pickupCheck.color = new Color(0.35f, 1f, 0.65f, 1f);
        pickupCheck.raycastTarget = false;
        pickupCheck.gameObject.SetActive(false);

        var previewObject = new GameObject("ItemPreview", typeof(RectTransform), typeof(RawImage));
        previewObject.transform.SetParent(previewFrame.transform, false);
        RectTransform previewRect = (RectTransform)previewObject.transform;
        previewRect.anchorMin = Vector2.zero;
        previewRect.anchorMax = Vector2.one;
        previewRect.offsetMin = new Vector2(2f, 2f);
        previewRect.offsetMax = new Vector2(-2f, -2f);
        RawImage preview = previewObject.GetComponent<RawImage>();
        preview.color = Color.white;
        preview.raycastTarget = false;
        pickupCheck.transform.SetAsLastSibling();

        GameObject menuToggleRoot = new GameObject("MenuEnabled", typeof(RectTransform),
            typeof(Image), typeof(Toggle), typeof(LayoutElement));
        menuToggleRoot.transform.SetParent(rowRoot.transform, false);
        LayoutElement menuToggleSize = menuToggleRoot.GetComponent<LayoutElement>();
        menuToggleSize.minWidth = menuToggleSize.preferredWidth = 24f;
        menuToggleSize.minHeight = menuToggleSize.preferredHeight = 24f;
        Image menuToggleBackground = menuToggleRoot.GetComponent<Image>();
        menuToggleBackground.color = GameUITheme.Surface;
        menuToggleBackground.raycastTarget = true;
        GameObject menuCheckObject = new GameObject("Checkmark", typeof(RectTransform), typeof(Image));
        menuCheckObject.transform.SetParent(menuToggleRoot.transform, false);
        RectTransform menuCheckRect = (RectTransform)menuCheckObject.transform;
        menuCheckRect.anchorMin = Vector2.zero;
        menuCheckRect.anchorMax = Vector2.one;
        menuCheckRect.offsetMin = new Vector2(3f, 3f);
        menuCheckRect.offsetMax = new Vector2(-3f, -3f);
        Image menuCheckImage = menuCheckObject.GetComponent<Image>();
        menuCheckImage.sprite = GameIconLibrary.GetSprite(GameIconId.Checkmark);
        menuCheckImage.preserveAspect = true;
        menuCheckImage.color = new Color(0.35f, 1f, 0.65f, 1f);
        menuCheckImage.raycastTarget = false;
        Toggle menuEnabledToggle = menuToggleRoot.GetComponent<Toggle>();
        menuEnabledToggle.targetGraphic = menuToggleBackground;
        menuEnabledToggle.graphic = menuCheckImage;
        menuEnabledToggle.isOn = true;
        menuToggleRoot.transform.SetAsFirstSibling();
        GameUITheme.ApplyTo(menuToggleRoot.transform);

        DemandRow row = new DemandRow
        {
            root = rowRoot,
            menuEnabledToggle = menuEnabledToggle,
            preview = preview,
            pickupDemandMetCheck = pickupCheck,
            itemName = CreateDemandCell(rowRoot.transform, "ItemName", string.Empty,
                DemandItemNameColumnWidth, false,
                19f, TextAlignmentOptions.MidlineLeft, GameUITheme.TextPrimary),
            rate = CreateDemandCell(rowRoot.transform, "Rate", string.Empty, DemandRateColumnWidth, false,
                15f, TextAlignmentOptions.MidlineRight, GameUITheme.TextPrimary),
            predictedRate = CreateDemandCell(rowRoot.transform, "PredictedRate", string.Empty, PredictedRateColumnWidth, false,
                15f, TextAlignmentOptions.MidlineRight, GameUITheme.TextPrimary),
            shiftTotal = CreateDemandCell(rowRoot.transform, "ShiftTotal", string.Empty, ShiftTotalColumnWidth, false,
                15f, TextAlignmentOptions.MidlineRight, GameUITheme.TextPrimary)
        };
        row.itemName.enableAutoSizing = true;
        row.itemName.fontSizeMin = 13f;
        row.itemName.fontSizeMax = 19f;
        row.itemName.overflowMode = TextOverflowModes.Ellipsis;
        row.menuEnabledToggle.onValueChanged.AddListener(isOn =>
        {
            CustomerOrderConfig config = ResolveOrderConfig();
            if (!IsPlanning || config == null || row.item == null) return;
            config.SetItemEnabled(row.item, isOn);
            GameSaveSlots.SaveEnabledMenuSelection(config);
            RefreshPlan();
        });
        row.menuToggle = CreateCompactButton(rowRoot.transform, "ToggleMenuItem", "Add",
            34f, 12f, HudTabColors.Strip);
        LayoutElement menuButtonSize = row.menuToggle.GetComponent<LayoutElement>();
        menuButtonSize.minWidth = menuButtonSize.preferredWidth = ShiftTotalColumnWidth;
        row.menuToggleLabel = row.menuToggle.GetComponentInChildren<TextMeshProUGUI>();
        row.menuToggle.onClick.AddListener(() =>
        {
            CustomerOrderConfig config = ResolveOrderConfig();
            if (!IsPlanning || config == null || row.item == null) return;
            config.SetItemEnabled(row.item, !config.IsItemEnabled(row.item));
            GameSaveSlots.SaveEnabledMenuSelection(config);
            RefreshPlan();
        });
        row.menuToggle.gameObject.SetActive(false);
        previewButton.onClick.AddListener(() => OpenRecipeForDemandItem(row.item));
        DelayedTooltip.Attach(previewButton, "View this item's recipe");
        rowRoot.SetActive(false);
        return row;
    }

    void OpenRecipeForDemandItem(ItemDefinition item)
    {
        if (item == null) return;
        IngredientsOrderUI recipes = FindFirstObjectByType<IngredientsOrderUI>(FindObjectsInactive.Include);
        recipes?.OpenRecipeForPlanItem(item);
    }

    static Button CreateCompactButton(Transform parent, string name, string label, float height,
        float fontSize, Color color)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline),
            typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        LayoutElement size = go.GetComponent<LayoutElement>();
        size.minHeight = size.preferredHeight = height;
        size.minWidth = 0f;
        size.preferredWidth = label == "REMOVE" || label == "CHANGE" ? 58f : 92f;
        size.flexibleWidth = 0f;
        Image image = go.GetComponent<Image>();
        image.color = color;
        ApplyWhiteButtonOutline(go.GetComponent<Outline>());
        Button button = go.GetComponent<Button>();
        GameUITheme.ApplyButton(button);

        GameObject labelObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        labelObject.transform.SetParent(go.transform, false);
        RectTransform labelRect = (RectTransform)labelObject.transform;
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(3f, 0f);
        labelRect.offsetMax = new Vector2(-3f, 0f);
        TextMeshProUGUI text = labelObject.GetComponent<TextMeshProUGUI>();
        text.text = label;
        text.fontSize = fontSize;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.Center;
        text.color = GameUITheme.TextPrimary;
        text.raycastTarget = false;
        text.enableAutoSizing = true;
        text.fontSizeMin = Mathf.Max(8f, fontSize - 2f);
        text.fontSizeMax = fontSize;
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;
        return button;
    }

    Texture GetMenuItemPreview(ItemDefinition item)
    {
        if (item == null) return null;

        // Prefer an authored product icon when one is available. Generated prefab
        // thumbnails can be blank for menu products whose order preview is supplied
        // by the menu configuration instead of ItemDefinition.prefab.
        if (item.previewIcon != null)
            return item.previewIcon.texture;

        GameObject prefab = item.prefab;
        if (prefab == null)
        {
            IngredientsOrderUI menuUi = FindFirstObjectByType<IngredientsOrderUI>(FindObjectsInactive.Include);
            CustomerOrderConfig config = ResolveOrderConfig();
            if (menuUi != null && config != null)
            {
                if (config.IsBurger(item)) prefab = menuUi.burgerPreviewPrefab;
                else if (config.IsFries(item)) prefab = menuUi.friesPreviewPrefab;
                else if (config.IsDrink(item)) prefab = menuUi.drinkPreviewPrefab;
            }
        }
        if (prefab != null)
        {
            Texture thumbnail = ItemPreviewThumbnails.GetPrefab(prefab, item.itemName);
            if (thumbnail != null) return thumbnail;
        }

        return ItemPreviewThumbnails.Get(item);
    }

    static GameObject CreateDemandColumnRow(Transform parent, string name, float height)
    {
        GameObject row = new GameObject(name, typeof(RectTransform),
            typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        row.transform.SetParent(parent, false);

        HorizontalLayoutGroup layout = row.GetComponent<HorizontalLayoutGroup>();
        layout.spacing = 4f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        LayoutElement size = row.GetComponent<LayoutElement>();
        size.minHeight = height;
        size.preferredHeight = height;
        return row;
    }

    static TextMeshProUGUI CreateDemandCell(Transform parent, string name, string value,
        float width, bool flexible, float fontSize, TextAlignmentOptions alignment, Color color)
    {
        bool isHeader = name.EndsWith("Header");
        TextMeshProUGUI text = CreateText(parent, name, value, fontSize,
            isHeader ? FontStyles.Bold : FontStyles.Normal, isHeader ? DemandHeaderHeight : 22f, color);
        text.alignment = alignment;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Truncate;

        LayoutElement size = text.GetComponent<LayoutElement>();
        size.minWidth = flexible ? 0f : width;
        size.preferredWidth = flexible ? 0f : width;
        size.flexibleWidth = flexible ? 1f : 0f;
        return text;
    }

    void BuildSupplyPlanSection(Transform parent)
    {
        supplyPlanRoot = new GameObject("PooledSupplyPlan", typeof(RectTransform),
            typeof(VerticalLayoutGroup), typeof(Image), typeof(LayoutElement));
        supplyPlanRoot.transform.SetParent(parent, false);
        Image background = supplyPlanRoot.GetComponent<Image>();
        background.color = new Color(GameUITheme.PanelSlate.r, GameUITheme.PanelSlate.g,
            GameUITheme.PanelSlate.b, 0.85f);
        VerticalLayoutGroup layout = supplyPlanRoot.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(10, 10, 8, 8);
        layout.spacing = 4f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        GameObject header = CreateDemandColumnRow(supplyPlanRoot.transform, "SupplyPlanHeader", 26f);
        TextMeshProUGUI heading = CreateDemandCell(header.transform, "SupplyPlanTitle",
            "SUPPLIER PLAN", 0f, true, 16f, TextAlignmentOptions.MidlineLeft, GameUITheme.Accent);
        heading.GetComponent<LayoutElement>().flexibleWidth = 1f;
        supplierUpgradeButton = CreateCompactButton(header.transform, "SupplierUpgrade",
            "UPGRADE", 28f, 12f, HudTabColors.Strip);
        LayoutElement upgradeSize = supplierUpgradeButton.GetComponent<LayoutElement>();
        upgradeSize.minWidth = upgradeSize.preferredWidth = 116f;
        supplierUpgradeLabel = supplierUpgradeButton.GetComponentInChildren<TextMeshProUGUI>();
        supplierUpgradeButton.onClick.AddListener(UpgradeSupplierCapacity);

        GameObject controls = CreateDemandColumnRow(supplyPlanRoot.transform, "PooledRateControls", 34f);
        supplierRateDecreaseButton = CreateCompactButton(controls.transform, "DecreaseSupplierRate", "−",
            32f, 18f, HudTabColors.Strip);
        supplierRateIncreaseButton = CreateCompactButton(controls.transform, "IncreaseSupplierRate", "+",
            32f, 18f, HudTabColors.Strip);
        foreach (Button stepButton in new[] { supplierRateDecreaseButton, supplierRateIncreaseButton })
        {
            LayoutElement size = stepButton.GetComponent<LayoutElement>();
            size.minWidth = size.preferredWidth = 38f;
        }
        pooledSupplyRateText = CreateDemandCell(controls.transform, "PooledSupplierRate",
            "0 / 50 ingredients/min", 0f, true, 16f, TextAlignmentOptions.Center, Color.white);
        supplierRateDecreaseButton.onClick.AddListener(() => AdjustPooledSupplyRate(-5));
        supplierRateIncreaseButton.onClick.AddListener(() => AdjustPooledSupplyRate(5));

        pooledSupplySummaryText = CreateText(supplyPlanRoot.transform, "SupplyPlanSummary",
            "Ingredient demand and projected stock", 13f, FontStyles.Normal, 34f,
            GameUITheme.TextPrimary);
        pooledSupplySummaryText.textWrappingMode = TextWrappingModes.Normal;

        GameObject tableHeader = CreateDemandColumnRow(supplyPlanRoot.transform, "SupplyIngredientHeader", 22f);
        CreateDemandCell(tableHeader.transform, "SupplyIngredientNameHeader", "INGREDIENT", 0f,
            true, 12f, TextAlignmentOptions.MidlineLeft, GameUITheme.TextSecondary);
        CreateDemandCell(tableHeader.transform, "SupplyIngredientNeedHeader", "SHIFT", 48f,
            false, 12f, TextAlignmentOptions.MidlineRight, GameUITheme.TextSecondary);
        CreateDemandCell(tableHeader.transform, "SupplyIngredientNeedRateHeader", "NEED / MIN", 62f,
            false, 11f, TextAlignmentOptions.MidlineRight, GameUITheme.TextSecondary);
        CreateDemandCell(tableHeader.transform, "SupplyIngredientStockHeader", "STOCK", 52f,
            false, 12f, TextAlignmentOptions.MidlineRight, GameUITheme.TextSecondary);
        CreateDemandCell(tableHeader.transform, "SupplyIngredientRateHeader", "IN / MIN", 56f,
            false, 11f, TextAlignmentOptions.MidlineRight, GameUITheme.TextSecondary);
        CreateDemandCell(tableHeader.transform, "SupplyIngredientProjectedHeader", "END", 44f,
            false, 12f, TextAlignmentOptions.MidlineRight, GameUITheme.TextSecondary);

        supplyPlanRowsRoot = new GameObject("SupplyIngredientRows", typeof(RectTransform),
            typeof(VerticalLayoutGroup), typeof(LayoutElement));
        supplyPlanRowsRoot.transform.SetParent(supplyPlanRoot.transform, false);
        VerticalLayoutGroup rowsLayout = supplyPlanRowsRoot.GetComponent<VerticalLayoutGroup>();
        rowsLayout.spacing = 1f;
        rowsLayout.childControlWidth = true;
        rowsLayout.childControlHeight = true;
        rowsLayout.childForceExpandWidth = true;
        rowsLayout.childForceExpandHeight = false;
    }

    SupplyPlanRow CreateSupplyPlanRow(int index)
    {
        GameObject root = CreateDemandColumnRow(supplyPlanRowsRoot.transform,
            "SupplyIngredient_" + index, 22f);
        return new SupplyPlanRow
        {
            root = root,
            itemName = CreateDemandCell(root.transform, "IngredientName", "Ingredient", 0f,
                true, 13f, TextAlignmentOptions.MidlineLeft, Color.white),
            need = CreateDemandCell(root.transform, "IngredientNeed", "0", 48f,
                false, 13f, TextAlignmentOptions.MidlineRight, GameUITheme.TextPrimary),
            needPerMinute = CreateDemandCell(root.transform, "IngredientNeedPerMinute", "0/min", 62f,
                false, 12f, TextAlignmentOptions.MidlineRight, GameUITheme.Accent),
            stock = CreateDemandCell(root.transform, "IngredientStock", "0/100", 52f,
                false, 13f, TextAlignmentOptions.MidlineRight, GameUITheme.TextPrimary),
            rate = CreateDemandCell(root.transform, "IngredientRate", "0", 56f,
                false, 13f, TextAlignmentOptions.MidlineRight, GameUITheme.TextPrimary),
            projected = CreateDemandCell(root.transform, "IngredientProjected", "0", 44f,
                false, 13f, TextAlignmentOptions.MidlineRight, GameUITheme.TextPrimary)
        };
    }

    void AdjustPooledSupplyRate(int delta)
    {
        KitchenInventory inventory = KitchenInventory.Instance;
        if (inventory == null || !ShiftPlanningUI.IsPlanning) return;
        int desired = Mathf.Clamp(inventory.ConfiguredSupplyRatePerMinute + delta,
            0, inventory.SupplierCapacityPerMinute);
        desired = (desired / 5) * 5;
        ApplyPooledSupplyRate(desired);
        RefreshSupplyPlan();
        FitPlanPanel();
        OnboardingTutorial.NotifySupplierRateChanged();
    }

    void UpgradeSupplierCapacity()
    {
        KitchenInventory inventory = KitchenInventory.Instance;
        if (inventory == null) return;
        if (inventory.TryUpgradeSupplierCapacity(out string reason))
        {
            Sfx.Play(SfxId.UiClick);
            RefreshSupplyPlan();
            FitPlanPanel();
        }
        else
        {
            if (pooledSupplySummaryText != null && !string.IsNullOrEmpty(reason))
                pooledSupplySummaryText.text = reason;
            Sfx.Play(SfxId.UiError);
        }
    }

    void ApplyPooledSupplyRate(int requestedRate)
    {
        KitchenInventory inventory = KitchenInventory.Instance;
        if (inventory == null) return;
        Dictionary<ItemDefinition, float> needs = GetForecastIngredientNeedsPerShift();
        var candidates = new List<ItemDefinition>();
        var maxRateByItem = new Dictionary<ItemDefinition, int>();
        float duration = Mathf.Max(1f, GetShiftDurationMinutes());
        foreach (KeyValuePair<ItemDefinition, float> pair in needs)
        {
            ItemDefinition item = pair.Key;
            if (item == null || !inventory.IsOrderItemUnlocked(item)) continue;
            int incoming = IngredientDeliveryService.Instance != null
                ? IngredientDeliveryService.Instance.GetIncomingCount(item) : 0;
            // Existing stock covers part of the shift requirement. The remaining
            // deficit determines the replenishment rate for this shift.
            float deficit = Mathf.Max(0f, pair.Value - inventory.GetCount(item) - incoming);
            int rate = Mathf.CeilToInt(deficit / duration / 5f) * 5;
            if (rate <= 0) continue;
            candidates.Add(item);
            maxRateByItem[item] = rate;
        }
        candidates.Sort((a, b) => string.Compare(a.itemName, b.itemName,
            System.StringComparison.OrdinalIgnoreCase));

        // Rebuild the ingredient mix from the pooled target, distributing each
        // 5-item/min block to the ingredient with the lowest current coverage.
        // This keeps a large demand from starving smaller ingredients.
        foreach (ItemDefinition item in inventory.GetOrderableItems())
            if (item != null) inventory.SetSupplyRatePerMinute(item, 0);
        var assigned = new Dictionary<ItemDefinition, int>();
        int capacity = Mathf.Min(requestedRate, inventory.SupplierCapacityPerMinute);
        for (int remaining = capacity; remaining >= 5; remaining -= 5)
        {
            ItemDefinition best = null;
            float bestCoverage = float.MaxValue;
            foreach (ItemDefinition item in candidates)
            {
                int current = assigned.TryGetValue(item, out int value) ? value : 0;
                if (current >= maxRateByItem[item]) continue;
                float coverage = current / (float)maxRateByItem[item];
                if (coverage < bestCoverage)
                {
                    bestCoverage = coverage;
                    best = item;
                }
            }
            if (best == null) break;
            assigned[best] = (assigned.TryGetValue(best, out int existing) ? existing : 0) + 5;
        }

        foreach (KeyValuePair<ItemDefinition, int> pair in assigned)
            inventory.SetSupplyRatePerMinute(pair.Key, pair.Value);
    }

    void RefreshSupplyPlan()
    {
        if (supplyPlanRoot == null) return;
        bool unlocked = MilestoneFeatures.SupplyPlanningUnlocked;
        supplyPlanRoot.SetActive(unlocked && !editingMenu);
        if (!unlocked || editingMenu) return;

        KitchenInventory inventory = KitchenInventory.Instance;
        Dictionary<ItemDefinition, float> needs = GetForecastIngredientNeedsPerShift();
        CustomerOrderConfig demandConfig = ResolveOrderConfig();
        int demandRevision = demandConfig != null ? demandConfig.DemandScheduleRevision : -1;
        if (inventory != null && ShiftPlanningUI.IsPlanning
            && demandRevision != lastAllocatedSupplyDemandRevision)
        {
            int configuredRate = inventory.ConfiguredSupplyRatePerMinute;
            if (configuredRate > 0)
                ApplyPooledSupplyRate(configuredRate);
            lastAllocatedSupplyDemandRevision = demandRevision;
        }
        var items = new List<ItemDefinition>();
        foreach (KeyValuePair<ItemDefinition, float> pair in needs)
            if (pair.Key != null && pair.Value > 0f && inventory != null
                && inventory.IsOrderItemUnlocked(pair.Key))
                items.Add(pair.Key);
        items.Sort((a, b) => string.Compare(a.itemName, b.itemName,
            System.StringComparison.OrdinalIgnoreCase));

        while (supplyPlanRows.Count < items.Count)
            supplyPlanRows.Add(CreateSupplyPlanRow(supplyPlanRows.Count));

        float totalNeed = 0f;
        float totalProjectedShortage = 0f;
        float shiftMinutes = Mathf.Max(1f, GetShiftDurationMinutes());
        float estimatedCost = 0f;
        int neededPooledRate = 0;
        for (int i = 0; i < items.Count; i++)
        {
            ItemDefinition item = items[i];
            float need = needs[item];
            int stock = inventory.GetCount(item);
            int incoming = IngredientDeliveryService.Instance != null
                ? IngredientDeliveryService.Instance.GetIncomingCount(item) : 0;
            int rate = inventory.GetSupplyRatePerMinute(item);
            float delivered = rate * shiftMinutes;
            int projectedStock = Mathf.Clamp(Mathf.FloorToInt(stock + incoming + delivered - need),
                0, KitchenInventory.MaxIngredientStock);
            float shortage = Mathf.Max(0f, need - stock - incoming - delivered);
            neededPooledRate += Mathf.CeilToInt(
                Mathf.Max(0f, need - stock - incoming) / shiftMinutes / 5f) * 5;
            totalNeed += need;
            totalProjectedShortage += shortage;
            float unitCost = inventory.GetPackSize(item) > 0
                ? inventory.GetPackPrice(item) / (float)inventory.GetPackSize(item) : 0f;
            estimatedCost += Mathf.Min(delivered, Mathf.Max(0f,
                KitchenInventory.MaxIngredientStock - stock - incoming + need)) * unitCost;

            SupplyPlanRow row = supplyPlanRows[i];
            row.itemName.text = item.itemName;
            row.need.text = Mathf.CeilToInt(need).ToString("N0");
            row.needPerMinute.text = (need / shiftMinutes).ToString("0.##") + "/min";
            row.stock.text = Mathf.Min(KitchenInventory.MaxIngredientStock, stock + incoming)
                .ToString("N0") + "/100";
            row.rate.text = rate.ToString("N0");
            row.projected.text = projectedStock.ToString("N0");
            row.root.SetActive(true);
        }
        for (int i = items.Count; i < supplyPlanRows.Count; i++)
            supplyPlanRows[i].root.SetActive(false);

        if (inventory != null)
        {
            pooledSupplyRateText.text = inventory.ConfiguredSupplyRatePerMinute.ToString("N0")
                + " / " + inventory.SupplierCapacityPerMinute.ToString("N0") + " ingredients/min";
            string coverage = totalProjectedShortage <= 0.01f
                ? "Forecast covered" : "Projected short " + Mathf.CeilToInt(totalProjectedShortage).ToString("N0");
            pooledSupplySummaryText.text = "SHIFT NEED  " + Mathf.CeilToInt(totalNeed).ToString("N0")
                + " ingredients     |     EST. SUPPLY COST  $" + Mathf.CeilToInt(estimatedCost).ToString("N0")
                + "     |     " + coverage;

            bool canUpgrade = inventory.CanUpgradeSupplierCapacity(out string reason);
            int nextCapacity = inventory.GetNextSupplierCapacityPerMinute();
            int upgradeCost = inventory.GetNextSupplierUpgradeCost();
            bool maxed = nextCapacity <= inventory.SupplierCapacityPerMinute;
            supplierUpgradeLabel.text = maxed ? "MAX CAPACITY"
                : "+" + (nextCapacity - inventory.SupplierCapacityPerMinute) + "/min  $" + upgradeCost;
            supplierUpgradeButton.interactable = canUpgrade;
            supplierUpgradeButton.gameObject.SetActive(!maxed);
            int rateLimit = Mathf.Min(inventory.SupplierCapacityPerMinute, neededPooledRate);
            supplierRateDecreaseButton.interactable = inventory.ConfiguredSupplyRatePerMinute > 0;
            supplierRateIncreaseButton.interactable = inventory.ConfiguredSupplyRatePerMinute < rateLimit;
        }
        LayoutRebuilder.MarkLayoutForRebuild(supplyPlanRoot.transform as RectTransform);
    }

    void RefreshPlan()
    {
        if (dayTitle != null)
            dayTitle.text = "DAY " + (timeManager != null ? timeManager.CurrentDay : 1) + "  |  PLAN";
        if (shiftDurationText != null)
            shiftDurationText.text = GetShiftDurationSummary();

        CustomerOrderConfig config = ResolveOrderConfig();
        goalItems.Clear();
        if (config == null)
        {
            lastPlanDemandRevision = -1;
            SetDemandEmptyState("Demand schedule is not ready yet.");
            RefreshSupplyPlan();
            FitPlanPanel();
            return;
        }

        config.SyncMenuToActiveMilestoneObjectives();
        bool fixedMenu = config.HasFixedMilestoneMenu;
        if (demandHeaderLeadingSpacer != null)
        {
            float leadingWidth = fixedMenu ? 72f : 44f;
            demandHeaderLeadingSpacer.minWidth = demandHeaderLeadingSpacer.preferredWidth = leadingWidth;
        }
        bool canEdit = !fixedMenu && !OnboardingTutorial.IsActive;
        editMenuButton.gameObject.SetActive(canEdit);
        editingMenu &= canEdit;
        planIntro.text = "Choose what to serve, review demand, and tune the kitchen before starting the shift.";
        planIntro.gameObject.SetActive(!fixedMenu);
        editMenuLabel.text = editingMenu ? "Done Editing" : "Edit Menu";
        shiftTotalHeader.text = editingMenu ? "MENU" : "SHIFT\nTOTAL";
        lastPlanDemandRevision = config.DemandScheduleRevision;

        var items = new List<ItemDefinition>(config.GetEnabledMenuItems());
        items.Sort((a, b) =>
        {
            int rateCompare = config.GetCustomerDemandPerMinute(b)
                .CompareTo(config.GetCustomerDemandPerMinute(a));
            if (rateCompare != 0) return rateCompare;
            string aName = a != null ? a.itemName : string.Empty;
            string bName = b != null ? b.itemName : string.Empty;
            return string.Compare(aName, bName, System.StringComparison.OrdinalIgnoreCase);
        });

        foreach (ItemDefinition item in items)
            if (item != null)
                goalItems.Add(item);

        if (selectedGoalItem != null && !ContainsGoalItem(selectedGoalItem.itemName))
            selectedGoalItem = null;
        if (selectedGoalItem == null && !string.IsNullOrEmpty(selectedGoalItemName))
            for (int i = 0; i < goalItems.Count; i++)
                if (goalItems[i].itemName == selectedGoalItemName)
                {
                    selectedGoalItem = goalItems[i];
                    break;
                }
        if (selectedGoalItem == null && goalItems.Count > 0)
            selectedGoalItem = goalItems[0];
        selectedGoalItemName = selectedGoalItem != null ? selectedGoalItem.itemName : string.Empty;

        List<ItemDefinition> visibleMenu = fixedMenu
            ? config.GetFixedMilestoneMenuItems()
            : goalItems;
        if (editingMenu)
        {
            visibleMenu = new List<ItemDefinition>();
            foreach (ItemDefinition item in config.GetMenuItems())
                if (config.IsCustomerRecipeUnlocked(item)) visibleMenu.Add(item);
        }
        EnsureDemandRowCapacity(visibleMenu.Count);
        if (visibleMenu.Count == 0)
        {
            SetDemandEmptyState(fixedMenu || editingMenu
                ? "No menu items available yet." : "Use Edit Menu to add items to serve.");
        }
        else
        {
            int visibleItems = visibleMenu.Count;
            for (int i = 0; i < visibleItems; i++)
            {
                ItemDefinition item = visibleMenu[i];
                bool itemEnabled = config.IsItemEnabled(item);
                float rate = config.GetCustomerDemandPerMinute(item);
                int shiftTotal = itemEnabled
                    ? Mathf.RoundToInt(rate * GetShiftDurationMinutes()) : 0;
                DemandRow row = demandRows[i];
                row.item = item;
                row.menuEnabledToggle.gameObject.SetActive(fixedMenu);
                row.menuEnabledToggle.interactable = !OnboardingTutorial.IsActive;
                row.menuEnabledToggle.SetIsOnWithoutNotify(itemEnabled);
                row.preview.texture = GetMenuItemPreview(item);
                row.preview.enabled = row.preview.texture != null;
                row.itemName.text = item.itemName;
                row.rate.text = itemEnabled ? rate.ToString("0.#") + "/min" : "OFF";
                row.predictedRate.text = FormatPredictedOutputRate(item);
                row.shiftTotal.text = itemEnabled ? shiftTotal.ToString("N0") : "-";
                RefreshPickupDemandCheck(row, config);
                row.shiftTotal.gameObject.SetActive(!editingMenu);
                row.menuToggle.gameObject.SetActive(editingMenu);
                row.menuToggleLabel.text = config.IsItemEnabled(item) ? "Remove" : "Add";
                row.root.SetActive(true);
            }
            for (int i = visibleItems; i < demandRows.Count; i++)
            {
                demandRows[i].item = null;
                demandRows[i].root.SetActive(false);
            }

            if (demandEmptyText != null) demandEmptyText.gameObject.SetActive(false);
            if (demandHeaderRow != null) demandHeaderRow.SetActive(true);
            if (demandRowsScroll != null) demandRowsScroll.gameObject.SetActive(true);
            SetDemandListHeight(visibleItems);
        }

        if (startShiftButton != null)
            startShiftButton.interactable = OnboardingTutorial.CanStartShiftFromPlan
                && (config.HasEnabledItems || !OnboardingTutorial.IsActive);
        RefreshSupplyPlan();
        FitPlanPanel();
    }

    void EnsureDemandRowCapacity(int count)
    {
        while (demandRows.Count < count)
            demandRows.Add(CreateDemandRow(demandRowsRoot.transform, demandRows.Count));
    }

    void RefreshPredictedOutputRates()
    {
        for (int i = 0; i < demandRows.Count; i++)
        {
            DemandRow row = demandRows[i];
            if (row == null || row.root == null || !row.root.activeSelf || row.item == null
                || row.predictedRate == null)
                continue;
            row.predictedRate.text = FormatPredictedOutputRate(row.item);
            RefreshPickupDemandCheck(row, ResolveOrderConfig());
        }
    }

    static void RefreshPickupDemandCheck(DemandRow row, CustomerOrderConfig config)
    {
        if (row?.pickupDemandMetCheck == null) return;
        bool showCheck = false;
        if (row.item != null && config != null)
        {
            float requiredRate = config.GetCustomerDemandPerMinute(row.item);
            ProductionManager production = ProductionManager.Instance;
            float predictedRate = production != null
                ? production.GetPredictedOutputPerMinute(row.item) : 0f;
            showCheck = requiredRate > 0f
                && predictedRate + 0.01f >= requiredRate
                && HasPickupConnectionForItem(row.item, production);
            if (!showCheck && row.item == config.friesItem
                && MilestoneProgressManager.Instance?.ActiveMilestoneId == "milestone_01"
                && OnboardingTutorial.HasCompletedFriesLineTutorial)
                showCheck = WorkerAssignmentLinkVisuals.HasCompletedPickupFlow(production, row.item);
        }
        row.pickupDemandMetCheck.gameObject.SetActive(showCheck);
    }

    static bool HasPickupConnectionForItem(ItemDefinition item, ProductionManager production)
    {
        if (item == null || production?.productionFlows == null) return false;
        foreach (ProductionFlowPlan flow in production.productionFlows)
        {
            if (flow == null) continue;
            flow.EnsureLegacyConnections();
            if (flow.connections == null) continue;
            foreach (ProductionFlowConnection edge in flow.connections)
            {
                if (edge?.from == null || edge.to == null
                    || edge.to.GetComponent<HeatLampStation>() == null)
                    continue;
                if (GetStationOutputItem(edge.from, production) == item)
                    return true;
            }
        }
        return false;
    }

    static ItemDefinition GetStationOutputItem(GameObject station, ProductionManager production)
    {
        if (station == null) return null;
        PantryStation pantry = station.GetComponent<PantryStation>();
        if (pantry != null) return pantry.selectedItem;
        FreezerStation freezer = station.GetComponent<FreezerStation>();
        if (freezer != null) return freezer.selectedItem;
        GrillStation grill = station.GetComponent<GrillStation>();
        if (grill != null) return grill.GetSelectedOutput();
        CuttingStation cutting = station.GetComponent<CuttingStation>();
        if (cutting != null) return cutting.GetSelectedRecipe()?.output;
        FryerStation fryer = station.GetComponent<FryerStation>();
        if (fryer != null) return fryer.GetSelectedOutput();
        AssemblyStation assembly = station.GetComponent<AssemblyStation>();
        if (assembly != null) return assembly.GetSelectedRecipe()?.output;
        DrinkStation drink = station.GetComponent<DrinkStation>();
        return drink != null ? production?.orderConfig?.drinkItem : null;
    }

    static string FormatPredictedOutputRate(ItemDefinition item)
    {
        ProductionManager production = ProductionManager.Instance;
        float rate = production != null && item != null
            ? production.GetPredictedOutputPerMinute(item) : 0f;
        return Mathf.Max(0f, rate).ToString("0.#") + "/min";
    }

    float GetShiftDurationMinutes()
    {
        if (timeManager == null) return 12f;
        float shiftHours = Mathf.Max(0f, timeManager.dayEndHour - timeManager.dayStartHour);
        return shiftHours * Mathf.Max(1f, timeManager.realSecondsPerGameHour) / 60f;
    }

    public static float GetPlannedShiftDurationMinutes()
    {
        return Instance != null ? Instance.GetShiftDurationMinutes() : 12f;
    }

    public static Dictionary<ItemDefinition, float> GetForecastIngredientNeedsPerShift()
    {
        return GetForecastIngredientNeedsPerShift(0);
    }

    public static Dictionary<ItemDefinition, float> GetForecastIngredientNeedsPerShift(int futureShiftOffset)
    {
        var requirements = new Dictionary<ItemDefinition, float>();
        if (Instance == null) return requirements;

        CustomerOrderConfig config = Instance.ResolveOrderConfig();
        if (config == null) return requirements;

        float shiftMinutes = Instance.GetShiftDurationMinutes();
        foreach (ItemDefinition item in config.GetEnabledMenuItems())
        {
            if (item == null) continue;
            float rate = config.GetCustomerDemandPerMinute(item);
            float shiftDemand = Mathf.Max(0f, rate) * shiftMinutes;
            AccumulateVendorIngredientNeeds(config, item, shiftDemand,
                requirements, new HashSet<ItemDefinition>());
        }
        return requirements;
    }

    string GetShiftDurationSummary()
    {
        string summary;
        if (timeManager == null)
            summary = "ARRIVALS 10:00 AM–10:00 PM | CLOSE 10:30 PM\n12.5 MINUTES AT 1x";
        else
        {
            float durationMinutes = (timeManager.ShiftCloseMinutes
                - timeManager.dayStartHour * 60f)
                * Mathf.Max(1f, timeManager.realSecondsPerGameHour) / 3600f;
            summary = "ARRIVALS " + FormatShiftHour(timeManager.dayStartHour)
                + "–" + FormatShiftHour(timeManager.dayEndHour)
                + " | CLOSE " + FormatShiftClock(timeManager.ShiftCloseMinutes)
                + "\n" + durationMinutes.ToString("0.#") + " MINUTES AT 1x";
        }

        int operatingCost = ProductionManager.Instance != null
            ? ProductionManager.Instance.GetShiftOperatingCost() : 0;
        return summary + "  |  SHIFT COST $" + operatingCost;
    }

    static string FormatShiftHour(int hour24)
    {
        int hour = ((hour24 % 24) + 24) % 24;
        int hour12 = hour % 12;
        if (hour12 == 0) hour12 = 12;
        return hour12 + ":00 " + (hour < 12 ? "AM" : "PM");
    }

    static string FormatShiftClock(float minutesFromMidnight)
    {
        int totalMinutes = Mathf.FloorToInt(minutesFromMidnight + 0.01f);
        int hour24 = ((totalMinutes / 60) % 24 + 24) % 24;
        int hour12 = hour24 % 12;
        if (hour12 == 0) hour12 = 12;
        return hour12 + ":" + (totalMinutes % 60).ToString("00")
            + " " + (hour24 < 12 ? "AM" : "PM");
    }

    void SetDemandEmptyState(string message)
    {
        if (demandEmptyText != null)
        {
            demandEmptyText.text = message;
            demandEmptyText.gameObject.SetActive(true);
        }
        if (demandHeaderRow != null) demandHeaderRow.SetActive(false);
        if (demandRowsScroll != null) demandRowsScroll.gameObject.SetActive(false);
    }

    void SetDemandListHeight(int rowCount)
    {
        if (demandRowsLayout == null) return;
        float height = Mathf.Min(rowCount, 6) * 53f;
        demandRowsScroll.vertical = rowCount > 6;
        demandRowsLayout.minHeight = height;
        demandRowsLayout.preferredHeight = height;
    }

    void FitPlanPanel()
    {
        if (panelRoot == null) return;
        RectTransform rect = panelRoot.transform as RectTransform;
        RectTransform canvasRect = panelRoot.transform.parent as RectTransform;
        if (rect == null) return;

        LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
        VerticalLayoutGroup layout = panelRoot.GetComponent<VerticalLayoutGroup>();
        float preferredHeight = layout != null ? layout.padding.vertical : 0f;
        int activeChildCount = 0;
        for (int i = 0; i < panelRoot.transform.childCount; i++)
        {
            RectTransform child = panelRoot.transform.GetChild(i) as RectTransform;
            if (child != null && child.gameObject.activeSelf)
            {
                LayoutElement childLayout = child.GetComponent<LayoutElement>();
                if (childLayout != null && childLayout.ignoreLayout)
                    continue;
                preferredHeight += LayoutUtility.GetPreferredHeight(child);
                activeChildCount++;
            }
        }
        if (layout != null)
            preferredHeight += layout.spacing * Mathf.Max(0, activeChildCount - 1);
        // Keep a small inset below Start Shift. Hidden UI elements do not add
        // phantom spacing to the plan card's measured height.
        float desiredHeight = IsPlanCompact
            ? 72f : Mathf.Max(360f, preferredHeight + 16f);
        float availableHeight = canvasRect != null
            ? Mathf.Max(240f, canvasRect.rect.height - 40f)
            : Mathf.Max(240f, Screen.height - 40f);
        float availableWidth = canvasRect != null ? canvasRect.rect.width : Screen.width;
        float demandTableWidth = 72f + DemandItemNameColumnWidth + DemandRateColumnWidth
            + PredictedRateColumnWidth + ShiftTotalColumnWidth + 16f;
        float planContentWidth = demandTableWidth + 36f;
        float width = IsPlanCompact
            ? Mathf.Min(360f, Mathf.Max(1f, availableWidth - 32f))
            : Mathf.Min(planContentWidth, Mathf.Max(320f, availableWidth - 40f));

        rect.sizeDelta = new Vector2(width, desiredHeight);
        rect.localScale = desiredHeight > availableHeight
            ? Vector3.one * (availableHeight / desiredHeight) : Vector3.one;
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
    }

    void StartShift()
    {
        CustomerOrderConfig config = ResolveOrderConfig();
        if (!OnboardingTutorial.CanStartShiftFromPlan || config == null
            || (!config.HasEnabledItems && OnboardingTutorial.IsActive)) return;
        if (TryGetStartShiftWarnings(out List<string> warnings)
            && ShowStartShiftWarning(warnings)) return;
        BeginShift();
    }

    bool TryGetStartShiftWarnings(out List<string> warnings)
    {
        warnings = new List<string>();
        CustomerOrderConfig config = ResolveOrderConfig();
        ProductionManager production = ProductionManager.Instance;
        if (config == null) return false;

        foreach (ItemDefinition item in config.GetEnabledMenuItems())
        {
            if (item == null) continue;
            float demand = config.GetCustomerDemandPerMinute(item);
            float predicted = production != null
                ? production.GetPredictedOutputPerMinute(item) : 0f;
            if (predicted + 0.01f < demand)
            {
                string predictedText = predicted <= 0.01f
                    ? "no output predicted"
                    : predicted.ToString("0.#") + "/min predicted";
                warnings.Add("OUTPUT SHORTFALL: " + item.itemName + ": " + predictedText
                    + "; " + demand.ToString("0.#") + "/min demand");
            }
        }

        return warnings.Count > 0;
    }

    static void AccumulateVendorIngredientNeeds(CustomerOrderConfig config, ItemDefinition output,
        float outputUnits, Dictionary<ItemDefinition, float> requiredIngredients,
        HashSet<ItemDefinition> path)
    {
        if (config == null || output == null || outputUnits <= 0f) return;
        if (config.GetVendorSupplyStation(output).HasValue)
        {
            requiredIngredients[output] = requiredIngredients.TryGetValue(output, out float current)
                ? current + outputUnits : outputUnits;
            return;
        }
        if (!path.Add(output)) return;

        IReadOnlyList<RecipeGraphNodeDefinition> recipes = config.GetProductionRecipes();
        RecipeGraphNodeDefinition producer = null;
        for (int i = 0; recipes != null && i < recipes.Count; i++)
        {
            RecipeGraphNodeDefinition candidate = recipes[i];
            if (candidate != null && candidate.output == output)
            {
                producer = candidate;
                break;
            }
        }
        if (producer?.inputs != null)
        {
            foreach (RecipeGraphInputDefinition input in producer.inputs)
                if (input != null && input.item != null)
                    AccumulateVendorIngredientNeeds(config, input.item,
                        outputUnits * Mathf.Max(1, input.amount), requiredIngredients, path);
        }

        path.Remove(output);
    }

    bool ShowStartShiftWarning(List<string> shortfalls)
    {
        if (startShiftWarningOverlay == null)
            EnsureStartShiftWarningDialog(ResolvePlayerUICanvas());
        if (startShiftWarningOverlay == null || startShiftWarningDetails == null) return false;

        var details = new StringBuilder();
        for (int i = 0; i < shortfalls.Count; i++)
        {
            if (i > 0) details.Append('\n');
            details.Append("- ").Append(shortfalls[i]);
        }
        startShiftWarningDetails.text = ISEVocabularyHighlighter.Highlight(details.ToString());
        LayoutElement detailsSize = startShiftWarningDetails.GetComponent<LayoutElement>();
        if (detailsSize != null)
        {
            float detailHeight = Mathf.Clamp(30f + shortfalls.Count * 22f, 54f, 360f);
            detailsSize.minHeight = detailsSize.preferredHeight = detailHeight;
        }

        Canvas canvas = startShiftWarningOverlay.GetComponentInParent<Canvas>();
        RectTransform canvasRect = canvas != null ? canvas.transform as RectTransform : null;
        if (canvasRect != null && startShiftWarningCardRect != null)
        {
            float width = Mathf.Min(620f, Mathf.Max(320f, canvasRect.rect.width - 48f));
            float desiredHeight = 260f + (detailsSize != null ? detailsSize.preferredHeight : 100f);
            float availableHeight = Mathf.Max(280f, canvasRect.rect.height - 48f);
            float height = Mathf.Min(desiredHeight, availableHeight);
            startShiftWarningCardRect.sizeDelta = new Vector2(width, height);
        }

        startShiftWarningOverlay.SetActive(true);
        if (panelRoot != null) panelRoot.SetActive(false);
        startShiftWarningOverlay.transform.SetAsLastSibling();
        Sfx.Play(SfxId.UiOpen);
        return true;
    }

    void CloseStartShiftWarning()
    {
        if (startShiftWarningOverlay != null)
            startShiftWarningOverlay.SetActive(false);
        Sfx.Play(SfxId.UiClick);
    }

    void ConfirmStartShiftAnyway()
    {
        if (!OnboardingTutorial.CanStartShiftFromPlan) return;
        if (startShiftWarningOverlay != null)
            startShiftWarningOverlay.SetActive(false);
        BeginShift();
    }

    void BeginShift()
    {
        if (!OnboardingTutorial.CanStartShiftFromPlan) return;
        editingMenu = false;
        ResolveOrderConfig()?.SyncMenuToActiveMilestoneObjectives();
        if (MilestoneProgressManager.Instance?.ActiveMilestoneId == "milestone_04"
            && CurrentOptimizationTrial is { readyToStart: true, started: false } trial)
        {
            UpdateOptimizationRates(trial, false);
            trial.started = true;
        }
        if (OnboardingTutorial.IsComplete && !MilestoneFeatures.SupplyPlanningUnlocked
            && KitchenInventory.Instance is KitchenInventory stock)
            foreach (KeyValuePair<ItemDefinition, float> need in GetForecastIngredientNeedsPerShift())
                stock.AddStock(need.Key, Mathf.Max(0, Mathf.CeilToInt(need.Value) - stock.GetCount(need.Key)));
        preShiftPlanningActive = false;
        timeManager?.BeginPlannedShift();
        CustomerSpawner.Instance?.BeginPlannedShiftDemandCycle();
        ProductionManager.Instance?.BeginShiftThroughputTracking();
        StoreStatisticsManager.Instance?.BeginShiftThroughputTracking();
        CaptureStationBaseline();
        MilestoneProgressManager.Instance?.BeginActiveShiftObjectives();
        planHiddenForStationPopup = false;
        if (panelRoot != null) panelRoot.SetActive(false);
        ShowLivePanel();
        // The planning/tutorial overlays can leave the primary navigation behind
        // another HUD layer. Restore it after the live status panel is shown so
        // Build and Business remain available/visible during the shift.
        EnsureMainHudNavigation();
        if (timeManager != null) timeManager.ReleaseExternalPause(PauseSource);
        OnboardingTutorial.NotifyTutorialShiftStarted();
        Sfx.Play(SfxId.UiClick);
    }

    static void ResetWorkersForPlanning()
    {
        KitchenEmployee[] workers = FindObjectsByType<KitchenEmployee>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (KitchenEmployee worker in workers)
            if (worker != null)
                worker.AbortCurrentWork();
    }

    public static void SetStationPopupOpen(bool isOpen)
    {
        ShiftPlanningUI planning = Instance;
        if (planning == null || planning.panelRoot == null) return;

        if (isOpen)
        {
            if (!planning.panelRoot.activeSelf) return;
            if (OnboardingTutorial.ShouldShowPlanCardDuringTutorial)
            {
                planning.planHiddenForStationPopup = false;
                return;
            }
            planning.planHiddenForStationPopup = true;
            planning.panelRoot.SetActive(false);
            return;
        }

        if (!planning.planHiddenForStationPopup) return;
        planning.planHiddenForStationPopup = false;
        if (planning.timeManager == null || planning.timeManager.IsShiftOver
            || !planning.initialized)
            return;

        planning.ShowAndFitPlanningPanel();
    }

    CustomerOrderConfig ResolveOrderConfig()
    {
        return ProductionManager.Instance != null && ProductionManager.Instance.orderConfig != null
            ? ProductionManager.Instance.orderConfig
            : FindFirstObjectByType<CustomerOrderConfig>();
    }

    bool ContainsGoalItem(string itemName)
    {
        if (string.IsNullOrEmpty(itemName)) return false;
        for (int i = 0; i < goalItems.Count; i++)
            if (goalItems[i] != null && goalItems[i].itemName == itemName)
                return true;
        return false;
    }

    void ShowLivePanel()
    {
        EnsurePanel();
        if (panelRoot != null) panelRoot.SetActive(false);
        if (livePanelRoot == null) return;
        if (goalItems.Count == 0) RefreshPlan();
        livePanelRoot.SetActive(true);
        livePanelRoot.transform.SetAsLastSibling();
        nextLiveRefreshTime = 0f;
        SetLivePanelCollapsed(true);
    }

    void SetLivePanelCollapsed(bool collapsed)
    {
        livePanelCollapsed = collapsed;
        liveCollapseLabel.text = collapsed ? "Expand" : "Collapse";
        liveStatsText.gameObject.SetActive(!collapsed);
        liveItemRatesText.gameObject.SetActive(!collapsed);
        liveDiagnosisText.gameObject.SetActive(!collapsed);
        if (collapsed)
            FitLivePanel();
        else
            RefreshLivePanel();
    }

    void RefreshLivePanel()
    {
        if (livePanelRoot == null) return;
        if (livePanelCollapsed)
        {
            FitLivePanel();
            return;
        }
        CustomerOrderConfig config = ResolveOrderConfig();
        ProductionManager production = ProductionManager.Instance;
        var items = config != null
            ? new List<ItemDefinition>(config.GetEnabledMenuItems())
            : new List<ItemDefinition>();
        items.RemoveAll(item => item == null);
        if (config != null)
            items.Sort((a, b) =>
            {
                int rateCompare = config.GetCustomerDemandPerMinute(b)
                    .CompareTo(config.GetCustomerDemandPerMinute(a));
                return rateCompare != 0 ? rateCompare
                    : string.Compare(a.itemName, b.itemName, System.StringComparison.OrdinalIgnoreCase);
            });

        var itemLines = new StringBuilder();
        itemLines.Append("<b><color=#D8B365>PICKUP / MIN</color></b>  ")
            .Append("<size=13>(DELIVERED / DEMAND)</size>");
        float totalDeliveredRate = 0f;
        float totalTargetRate = 0f;
        float coveredTargetRate = 0f;
        foreach (ItemDefinition item in items)
        {
            float targetRate = config.GetCustomerDemandPerMinute(item);
            float deliveredRate = production != null
                ? production.GetPickupDeliveryRatePerMinute(item) : 0f;
            totalDeliveredRate += deliveredRate;
            totalTargetRate += targetRate;
            coveredTargetRate += Mathf.Min(deliveredRate, targetRate);
            itemLines.Append('\n').Append(item.itemName).Append("   <b>")
                .Append(deliveredRate.ToString("0.#")).Append("</b> / ")
                .Append(targetRate.ToString("0.#"));
        }
        if (items.Count == 0)
            itemLines.Append("\nNo enabled menu items.");

        float demandCoverage = totalTargetRate > 0f
            ? coveredTargetRate / totalTargetRate * 100f : 0f;
        StoreStatisticsManager stats = StoreStatisticsManager.Instance;
        if (liveStatsText != null)
            liveStatsText.text = "<b><color=#D8B365>OUTPUT</color></b>  "
                + totalDeliveredRate.ToString("0.#") + "/min     "
                + "<b><color=#D8B365>DEMAND</color></b>  " + demandCoverage.ToString("0") + "%"
                + "\n<b><color=#D8B365>ORDERS</color></b>  "
                + (stats != null ? stats.ThroughputOrdersPerMinute : 0f).ToString("0.#")
                + "/min     "
                + "<b><color=#D8B365>AVG WAIT</color></b>  "
                + (stats != null ? stats.AverageWaitTimeTodaySeconds : 0f).ToString("0") + "s";
        if (liveItemRatesText != null)
            liveItemRatesText.text = itemLines.ToString();

        string diagnosis = BuildShiftProductionDiagnosis();
        if (liveDiagnosisText != null)
            liveDiagnosisText.text = string.IsNullOrEmpty(diagnosis)
                ? "<b><color=#6F9D89>STATUS</color></b>\nNo major station delay detected."
                : "<b><color=#D8B365>ATTENTION</color></b>\n" + diagnosis;

        FitLivePanel();
    }

    void FitLivePanel()
    {
        var rect = (RectTransform)livePanelRoot.transform;
        var canvasRect = (RectTransform)rect.parent;
        var layout = livePanelRoot.GetComponent<VerticalLayoutGroup>();
        float width = livePanelCollapsed ? CompactLivePanelWidth : LivePanelWidth;
        float contentWidth = width - layout.padding.horizontal;
        float height = layout.padding.vertical + 34f;
        foreach (RectTransform child in rect)
        {
            var label = child.GetComponent<TextMeshProUGUI>();
            if (label == null || !child.gameObject.activeSelf) continue;
            var size = child.GetComponent<LayoutElement>();
            float textHeight = label.GetPreferredValues(label.text, contentWidth, float.PositiveInfinity).y;
            size.minHeight = size.preferredHeight = Mathf.Ceil(textHeight) + 4f;
            height += layout.spacing + size.preferredHeight;
        }
        rect.sizeDelta = new Vector2(width, height);
        float fitScale = Mathf.Min((canvasRect.rect.width - 40f) / width,
            (canvasRect.rect.height - 40f) / height);
        rect.localScale = Vector3.one * Mathf.Clamp(fitScale, 0.1f, 1f);
    }

    static Transform CreatePanelHeader(Transform parent, string name)
    {
        var header = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup));
        header.transform.SetParent(parent, false);
        var layout = header.GetComponent<HorizontalLayoutGroup>();
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = layout.childForceExpandHeight = false;
        return header.transform;
    }

    static Button CreateCollapseButton(Transform parent, string name)
    {
        Button button = CreateButton(parent, name, "Collapse");
        button.image.color = HudTabColors.Strip;
        var size = button.GetComponent<LayoutElement>();
        size.minHeight = size.preferredHeight = 34f;
        size.minWidth = size.preferredWidth = 104f;
        return button;
    }
    void CaptureStationBaseline()
    {
        stationBaseline.Clear();
        hasSavedStationBaseline = false;
        StationNode[] nodes = FindObjectsByType<StationNode>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (StationNode node in nodes)
        {
            if (node == null) continue;
            StationRuntimeMetrics metrics = StationRuntimeMetrics.EnsureOn(node.gameObject);
            if (metrics == null) continue;
            string stationGuid = node.StableStationId;
            if (string.IsNullOrEmpty(stationGuid)) continue;
            stationBaseline[stationGuid] = new StationSnapshot
            {
                working = metrics.WorkingSeconds,
                starved = metrics.StarvedSeconds,
                blocked = metrics.BlockedSeconds,
                idle = metrics.IdleSeconds
            };
        }
        hasSavedStationBaseline = stationBaseline.Count > 0;
    }

    public static string GetShiftProductionDiagnosis()
    {
        return Instance != null ? Instance.BuildShiftProductionDiagnosis() : string.Empty;
    }

    /// <summary>Shift-average productive uptime across process stations, excluding storage and service stations.</summary>
    public static float GetShiftSystemEfficiencyPercent()
    {
        return Instance != null ? Instance.CalculateShiftSystemEfficiencyPercent() : 0f;
    }

    public static bool HasShiftSystemEfficiencySample => Instance != null
        && Instance.HasShiftSystemEfficiencyBaseline();

    float CalculateShiftSystemEfficiencyPercent()
    {
        if (!hasSavedStationBaseline) return 0f;
        float working = 0f;
        float blocked = 0f;
        float starved = 0f;
        float idle = 0f;
        HashSet<string> countedStationIds = new HashSet<string>(System.StringComparer.Ordinal);
        ProductionManager production = ProductionManager.Instance;
        List<ProductionFlowPlan> flows = production != null ? production.productionFlows : null;
        if (flows == null) return 0f;

        foreach (ProductionFlowPlan flow in flows)
        {
            if (flow?.stations == null) continue;
            foreach (GameObject station in flow.stations)
            {
                if (station == null) continue;
                StationNode node = station.GetComponent<StationNode>();
                if (node == null || IsExcludedFromSystemEfficiency(node)) continue;

                string stationGuid = node.StableStationId;
                if (string.IsNullOrEmpty(stationGuid) || !countedStationIds.Add(stationGuid)) continue;
                StationRuntimeMetrics metrics = node.GetComponent<StationRuntimeMetrics>();
                if (metrics == null) continue;

                stationBaseline.TryGetValue(stationGuid, out StationSnapshot start);
                working += Mathf.Max(0f, metrics.WorkingSeconds - start.working);
                blocked += Mathf.Max(0f, metrics.BlockedSeconds - start.blocked);
                starved += Mathf.Max(0f, metrics.StarvedSeconds - start.starved);
                idle += Mathf.Max(0f, metrics.IdleSeconds - start.idle);
            }
        }

        float observed = working + blocked + starved + idle;
        return observed > 0.01f ? working * 100f / observed : 0f;
    }

    bool HasShiftSystemEfficiencyBaseline()
    {
        if (!hasSavedStationBaseline) return false;
        ProductionManager production = ProductionManager.Instance;
        List<ProductionFlowPlan> flows = production != null ? production.productionFlows : null;
        if (flows == null) return false;

        HashSet<string> countedStationIds = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (ProductionFlowPlan flow in flows)
        {
            if (flow?.stations == null) continue;
            foreach (GameObject station in flow.stations)
            {
                if (station == null) continue;
                StationNode node = station.GetComponent<StationNode>();
                if (node == null || IsExcludedFromSystemEfficiency(node)) continue;
                string stationGuid = node.StableStationId;
                if (!string.IsNullOrEmpty(stationGuid)
                    && stationBaseline.ContainsKey(stationGuid)
                    && countedStationIds.Add(stationGuid))
                    return true;
            }
        }
        return false;
    }

    static bool IsExcludedFromSystemEfficiency(StationNode node)
    {
        GameObject station = node.gameObject;
        return station.GetComponent<FreezerStation>() != null
            || station.GetComponent<PantryStation>() != null
            || station.GetComponent<Register>() != null
            || station.GetComponent<HeatLampStation>() != null;
    }

    public static string GetShiftComparisonSummary()
    {
        return Instance != null ? Instance.BuildShiftComparisonSummary() : string.Empty;
    }

    ItemDefinition[] OptimizationProducts()
    {
        CustomerOrderConfig menu = ResolveOrderConfig();
        return menu != null ? new[] { menu.superBurgerItem, menu.cheeseBaconFriesItem,
            menu.whippedCreamSprinkleShakeItem } : System.Array.Empty<ItemDefinition>();
    }

    internal bool CanRecordOptimizationBaseline()
    {
        CustomerOrderConfig menu = ResolveOrderConfig();
        if (menu == null) return false;
        return menu.IsItemEnabled(menu.superBurgerItem)
            && menu.IsItemEnabled(menu.cheeseBaconFriesItem)
            && menu.IsItemEnabled(menu.whippedCreamSprinkleShakeItem);
    }

    internal void RecordOptimizationBaseline()
    {
        optimizationTrial = new OptimizationTrial
        {
            day = GameTimeManager.Instance?.CurrentDay ?? 0,
            originalSetup = GetOptimizationSetup()
        };
        UpdateOptimizationRates(optimizationTrial, true);
    }

    internal bool HasOptimizationChange()
    {
        return CurrentOptimizationTrial != null
            && CurrentOptimizationTrial.originalSetup != GetOptimizationSetup();
    }

    static void AppendOptimizationStation(StringBuilder text, GameObject station)
    {
        if (station == null || !station.activeInHierarchy) return;
        StationNode node = station.GetComponent<StationNode>();
        text.Append(node != null ? node.StableStationId : station.name)
            .Append(station.transform.position.ToString("F3", System.Globalization.CultureInfo.InvariantCulture))
            .Append(station.transform.rotation.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)).Append('|');
    }

    static string GetOptimizationSetup()
    {
        var text = new StringBuilder();
        ProductionManager production = ProductionManager.Instance;
        if (production?.productionFlows != null)
        {
            foreach (ProductionFlowPlan flow in production.productionFlows)
            {
                if (flow == null) continue;
                text.Append("Flow ").Append(flow.workers?.Count ?? 0).Append('|');
                if (flow.stations != null)
                    foreach (GameObject station in flow.stations) AppendOptimizationStation(text, station);
                if (flow.connections == null) continue;
                foreach (ProductionFlowConnection edge in flow.connections)
                {
                    if (edge == null) continue;
                    AppendOptimizationStation(text, edge.from);
                    AppendOptimizationStation(text, edge.to);
                }
            }
        }
        KitchenInventory stock = KitchenInventory.Instance;
        if (stock != null)
            foreach (ItemDefinition item in stock.GetOrderableItems())
                if (item != null) text.Append(item.name).Append('=').Append(stock.GetSupplyRatePerMinute(item)).Append('|');
        return text.ToString();
    }

    void UpdateOptimizationRates(OptimizationTrial trial, bool baseline)
    {
        CustomerOrderConfig menu = ResolveOrderConfig();
        ProductionManager production = ProductionManager.Instance;
        if (IsPlanning && production != null && production.useScheduledProduction)
        {
            production.ScheduledProduction.RequestConfigurationCheck();
            production.ScheduledProduction.Tick();
        }
        trial.ingredientShortage = GetOptimizationIngredientShortage();
        if (baseline) trial.baselineIngredientShortage = trial.ingredientShortage;
        foreach (ItemDefinition item in OptimizationProducts())
        {
            if (item == null) continue;
            float demand = menu.GetCustomerDemandPerMinute(item);
            float prediction = production?.GetPredictedOutputPerMinute(item) ?? 0f;
            if (baseline)
                trial.products.Add(new OptimizationResult { itemName = item.itemName,
                    baselineDemand = demand, baselinePrediction = prediction, demand = demand, prediction = prediction });
            else
            {
                OptimizationResult product = trial.products.Find(value => value.itemName == item.itemName);
                if (product == null) continue;
                product.demand = demand;
                product.prediction = prediction;
            }
        }
    }

    int GetOptimizationIngredientShortage()
    {
        KitchenInventory stock = KitchenInventory.Instance;
        if (stock == null) return 0;
        float duration = GetShiftDurationMinutes();
        int shortage = 0;
        foreach (KeyValuePair<ItemDefinition, float> need in GetForecastIngredientNeedsPerShift())
        {
            ItemDefinition item = need.Key;
            int incoming = IngredientDeliveryService.Instance?.GetIncomingCount(item) ?? 0;
            float available = stock.GetCount(item) + incoming + stock.GetSupplyRatePerMinute(item) * duration;
            shortage += Mathf.CeilToInt(Mathf.Max(0f, need.Value - available));
        }
        return shortage;
    }

    internal void CompareOptimizationForecasts()
    {
        if (CurrentOptimizationTrial == null) return;
        UpdateOptimizationRates(optimizationTrial, false);
        optimizationTrial.compared = true;
    }

    internal string GetOptimizationLiveResults()
    {
        ProductionManager production = ProductionManager.Instance;
        var lines = new List<string>();
        foreach (ItemDefinition item in OptimizationProducts())
        {
            if (item == null) continue;
            float demand = ResolveOrderConfig().GetCustomerDemandPerMinute(item);
            float output = production?.GetPickupDeliveryRatePerMinute(item) ?? 0f;
            lines.Add(demand > 0 ? $"{item.itemName}: {output:0.#} / {demand:0.#}" : item.itemName + ": off menu");
        }
        return string.Join("\n", lines);
    }

    internal void RecordOptimizationPickup(CustomerOrder order)
    {
        if (!(CurrentOptimizationTrial is { started: true, completed: false } trial) || order?.lines == null) return;
        foreach (CustomerOrder.OrderLine line in order.lines)
        {
            if (line.item == null || line.quantity <= 0) continue;
            OptimizationResult product = trial.products.Find(value => value.itemName == line.item.itemName);
            if (product != null) product.delivered += line.quantity;
        }
    }

    internal static string GetOptimizationShiftSummary()
    {
        if (!(Instance?.CurrentOptimizationTrial is { completed: true } trial)) return string.Empty;
        var results = new List<string>();
        foreach (OptimizationResult item in trial.products)
        {
            float actualRate = item.delivered / Mathf.Max(0.01f, trial.shiftMinutes);
            results.Add(item.demand > 0f
                ? $"{item.itemName}: {item.delivered} ({actualRate:0.#}/min)" : item.itemName + ": off menu");
        }
        return string.Join("  ·  ", results);
    }

    public static SavedState CaptureSaveState()
    {
        return Instance != null ? Instance.MakeSavedState() : new SavedState();
    }

    public static void RestoreSaveState(SavedState state, bool hasIdleStationBaselines = true)
    {
        pendingRestoreState = CloneSavedState(state);
        pendingRestoreHasIdleBaseline = hasIdleStationBaselines;
        hasPendingRestoreState = true;
        if (Instance != null)
            Instance.ApplySaveState(pendingRestoreState, pendingRestoreHasIdleBaseline);
    }

    SavedState MakeSavedState()
    {
        var state = new SavedState
        {
            selectedGoalItemName = selectedGoalItemName,
            latestShift = CloneResult(latestShift),
            previousShift = CloneResult(previousShift),
            optimizationTrial = CloneOptimizationTrial(optimizationTrial)
        };
        foreach (KeyValuePair<string, StationSnapshot> entry in stationBaseline)
            state.stationBaselines.Add(new StationBaselineRecord
            {
                stationGuid = entry.Key,
                working = entry.Value.working,
                starved = entry.Value.starved,
                blocked = entry.Value.blocked,
                idle = entry.Value.idle
            });
        return state;
    }

    void ApplySaveState(SavedState state, bool hasIdleStationBaselines)
    {
        selectedGoalItemName = state != null ? state.selectedGoalItemName : string.Empty;
        latestShift = state != null ? CloneResult(state.latestShift) : null;
        previousShift = state != null ? CloneResult(state.previousShift) : null;
        optimizationTrial = CloneOptimizationTrial(state?.optimizationTrial);
        stationBaseline.Clear();
        if (state != null && state.stationBaselines != null)
        {
            foreach (StationBaselineRecord saved in state.stationBaselines)
            {
                if (saved == null || string.IsNullOrEmpty(saved.stationGuid)) continue;
                stationBaseline[saved.stationGuid] = new StationSnapshot
                {
                    working = Mathf.Max(0f, saved.working),
                    starved = Mathf.Max(0f, saved.starved),
                    blocked = Mathf.Max(0f, saved.blocked),
                    idle = hasIdleStationBaselines
                        ? Mathf.Max(0f, saved.idle)
                        : FindCurrentStationIdleBaseline(saved.stationGuid)
                };
            }
        }
        hasSavedStationBaseline = stationBaseline.Count > 0;
        selectedGoalItem = null;
        hasPendingRestoreState = false;
    }

    static float FindCurrentStationIdleBaseline(string stationGuid)
    {
        StationNode[] nodes = FindObjectsByType<StationNode>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (StationNode node in nodes)
        {
            if (node == null || node.StableStationId != stationGuid) continue;
            StationRuntimeMetrics metrics = node.GetComponent<StationRuntimeMetrics>();
            return metrics != null ? metrics.IdleSeconds : 0f;
        }
        return 0f;
    }

    static SavedState CloneSavedState(SavedState state)
    {
        if (state == null) return null;
        var clone = new SavedState
        {
            selectedGoalItemName = state.selectedGoalItemName,
            latestShift = CloneResult(state.latestShift),
            previousShift = CloneResult(state.previousShift),
            optimizationTrial = CloneOptimizationTrial(state.optimizationTrial),
            stationBaselines = state.stationBaselines != null
                ? new List<StationBaselineRecord>(state.stationBaselines.Count)
                : new List<StationBaselineRecord>()
        };
        if (state.stationBaselines != null)
            foreach (StationBaselineRecord baseline in state.stationBaselines)
                if (baseline != null)
                    clone.stationBaselines.Add(new StationBaselineRecord
                    {
                        stationGuid = baseline.stationGuid,
                        working = baseline.working,
                        starved = baseline.starved,
                        blocked = baseline.blocked,
                        idle = baseline.idle
                    });
        return clone;
    }

    static ShiftResult CloneResult(ShiftResult result)
    {
        return result == null ? null : new ShiftResult
        {
            itemName = result.itemName,
            targetRate = result.targetRate,
            deliveredRate = result.deliveredRate,
            ordersServed = result.ordersServed,
            averageWait = result.averageWait
        };
    }

    static OptimizationTrial CloneOptimizationTrial(OptimizationTrial trial)
    {
        if (trial?.products == null) return null;
        var clone = new OptimizationTrial { day = trial.day, originalSetup = trial.originalSetup,
            compared = trial.compared, readyToStart = trial.readyToStart, started = trial.started,
            completed = trial.completed, shiftMinutes = trial.shiftMinutes,
            baselineIngredientShortage = trial.baselineIngredientShortage, ingredientShortage = trial.ingredientShortage };
        foreach (OptimizationResult item in trial.products)
            if (item != null) clone.products.Add(new OptimizationResult { itemName = item.itemName,
                baselineDemand = item.baselineDemand, baselinePrediction = item.baselinePrediction,
                demand = item.demand, prediction = item.prediction, delivered = item.delivered });
        return clone;
    }

    void RecordShiftCompletion()
    {
        if (CurrentOptimizationTrial is { started: true } trial)
        {
            trial.shiftMinutes = timeManager != null
                ? Mathf.Max(0f, timeManager.CurrentMinutes - timeManager.dayStartHour * 60f)
                    * Mathf.Max(1f, timeManager.realSecondsPerGameHour) / 3600f
                : GetPlannedShiftDurationMinutes();
            trial.completed = true;
        }
        if (selectedGoalItem == null) return;
        CustomerOrderConfig config = ResolveOrderConfig();
        StoreStatisticsManager stats = StoreStatisticsManager.Instance;
        previousShift = CloneResult(latestShift);
        latestShift = new ShiftResult
        {
            itemName = selectedGoalItem.itemName,
            targetRate = config != null ? config.GetCustomerDemandPerMinute(selectedGoalItem) : 0f,
            deliveredRate = ProductionManager.Instance != null
                ? ProductionManager.Instance.GetPickupDeliveryRatePerMinute(selectedGoalItem) : 0f,
            ordersServed = stats != null ? stats.OrdersCompletedToday : 0,
            averageWait = stats != null ? stats.AverageWaitTimeTodaySeconds : 0f
        };
    }

    string BuildShiftComparisonSummary()
    {
        if (latestShift == null || string.IsNullOrEmpty(latestShift.itemName))
            return string.Empty;
        string line = latestShift.itemName + " delivered " + latestShift.deliveredRate.ToString("0.0")
            + "/" + latestShift.targetRate.ToString("0.#") + " items/min";
        if (previousShift != null && previousShift.itemName == latestShift.itemName)
        {
            float change = latestShift.deliveredRate - previousShift.deliveredRate;
            line += change >= 0f
                ? " (up " + change.ToString("0.0") + "/min from the previous shift)."
                : " (down " + Mathf.Abs(change).ToString("0.0") + "/min from the previous shift).";
        }
        else
            line += ". Orders served " + latestShift.ordersServed
                + "; average wait " + latestShift.averageWait.ToString("0") + "s.";
        return line;
    }

    string BuildShiftProductionDiagnosis()
    {
        diagnosedStation = null;
        StationIssue worstIssue = null;
        StationNode[] nodes = FindObjectsByType<StationNode>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (StationNode node in nodes)
        {
            if (node == null) continue;
            StationRuntimeMetrics metrics = node.GetComponent<StationRuntimeMetrics>();
            if (metrics == null) continue;

            string stationGuid = node.StableStationId;
            if (string.IsNullOrEmpty(stationGuid)) continue;
            stationBaseline.TryGetValue(stationGuid, out StationSnapshot start);
            float working = Mathf.Max(0f, metrics.WorkingSeconds - start.working);
            float starved = Mathf.Max(0f, metrics.StarvedSeconds - start.starved);
            float blocked = Mathf.Max(0f, metrics.BlockedSeconds - start.blocked);
            float neededTime = working + starved + blocked;
            if (neededTime < 10f) continue;

            bool isBlocked = blocked >= starved;
            float lostTime = isBlocked ? blocked : starved;
            float share = lostTime / neededTime;
            if (share < 0.12f || lostTime < 5f) continue;
            if (worstIssue == null || lostTime > worstIssue.lostSeconds)
            {
                worstIssue = new StationIssue
                {
                    node = node,
                    lostSeconds = lostTime,
                    share = share,
                    blocked = isBlocked
                };
            }
        }

        if (worstIssue == null || worstIssue.node == null) return string.Empty;
        diagnosedStation = worstIssue.node;
        string stationName = diagnosedStation.DisplayName;
        string percent = Mathf.RoundToInt(worstIssue.share * 100f) + "%";
        string duration = worstIssue.lostSeconds.ToString("0") + "s";
        return worstIssue.blocked
            ? stationName + " · OUTPUT BLOCKED " + percent + " (" + duration
                + ")\nCheck its downstream link and available buffer space."
            : stationName + " · INPUT STARVED " + percent + " (" + duration
                + ")\nCheck its incoming link and worker coverage.";
    }
    static Canvas ResolvePlayerUICanvas()
    {
        GameObject playerUi = GameObject.Find("PlayerUI");
        if (playerUi != null)
        {
            Canvas canvas = playerUi.GetComponent<Canvas>();
            if (canvas != null) return canvas;
        }

        TitleScreenController title = FindFirstObjectByType<TitleScreenController>();
        if (title != null && title.inGameUIRoot != null)
        {
            Canvas canvas = title.inGameUIRoot.GetComponent<Canvas>();
            if (canvas != null) return canvas;
        }
        return FindFirstObjectByType<Canvas>();
    }

    static TextMeshProUGUI CreateText(Transform parent, string name, string value, float size,
        FontStyles style, float height, Color color)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        TextMeshProUGUI text = go.GetComponent<TextMeshProUGUI>();
        text.text = value;
        text.fontSize = size;
        text.fontStyle = style;
        text.color = color;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;
        LayoutElement sizeHint = go.GetComponent<LayoutElement>();
        sizeHint.minHeight = height;
        sizeHint.preferredHeight = height;
        return text;
    }

    static Button CreateButton(Transform parent, string name, string label)
    {
        GameObject go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button),
            typeof(Outline), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        LayoutElement size = go.GetComponent<LayoutElement>();
        size.minHeight = 48f;
        size.preferredHeight = 48f;
        Image image = go.GetComponent<Image>();
        image.color = GameUITheme.Positive;
        ApplyWhiteButtonOutline(go.GetComponent<Outline>());
        Button button = go.GetComponent<Button>();
        GameUITheme.ApplyButton(button);

        GameObject labelObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        labelObject.transform.SetParent(go.transform, false);
        RectTransform labelRect = (RectTransform)labelObject.transform;
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = Vector2.zero;
        labelRect.offsetMax = Vector2.zero;
        TextMeshProUGUI text = labelObject.GetComponent<TextMeshProUGUI>();
        text.text = label;
        text.fontSize = 16f;
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.Center;
        text.color = Color.white;
        text.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;
        return button;
    }

    static void ApplyWhiteButtonOutline(Outline outline)
    {
        if (outline == null) return;
        outline.effectColor = new Color(1f, 1f, 1f, 0.9f);
        outline.effectDistance = new Vector2(1.25f, -1.25f);
        outline.useGraphicAlpha = false;
    }
}
