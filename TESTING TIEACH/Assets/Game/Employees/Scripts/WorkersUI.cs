using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Management screen Workers tab: hire staff, design production flows by clicking stations, assign workers.
/// </summary>
public class WorkersUI : MonoBehaviour
{
    struct StationHealthEntry
    {
        public StationNode station;
        public StationRuntimeMetrics metrics;
        public float workingPercent;
    }

    [Header("Header")]
    public TextMeshProUGUI countText;
    public TextMeshProUGUI costText;
    public TextMeshProUGUI hintText;
    public Button hireButton;

    [Header("List")]
    public GameObject workerCardPrefab;
    public Transform cardContainer;
    public ScrollRect workerCardsScroll;
    public Component TutorialFlowHeaderTarget => flowHeaderLabel;
    public Component TutorialFlowTabsTarget => flowTabsScroll != null ? flowTabsScroll : flowListRow as Component;
    public Button GetTutorialFlowTab(ProductionFlowPlan flow)
    {
        int index = displayedTabFlows.IndexOf(flow);
        return index >= 0 ? displayedTabButtons[index] : null;
    }
    public Component TutorialCreateFlowTarget => null;
    public Component TutorialEditFlowTarget => null;
    public Component TutorialWorkerCardsTarget
    {
        get
        {
            if (workerCardsScroll == null) return cardContainer as Component;
            Image image = workerCardsScroll.GetComponent<Image>();
            if (image != null) return image;
            return workerCardsScroll.viewport;
        }
    }

    ProductionManager production;
    bool listenerAdded;
    bool layoutApplied;
    Transform configuredCardContainer;
    RectTransform flowPanel;
    Transform productionFlowsPanel;
    Transform flowListRow;
    Transform flowTabsContent;
    ScrollRect flowTabsScroll;
    Transform stepRow;
    Transform workerRow;
    TextMeshProUGUI flowStatus;
    Transform systemEfficiencyRoot;
    TextMeshProUGUI systemEfficiencyExplanation;
    Transform stationHealthTable;
    Transform stationHealthHeaderRow;
    TextMeshProUGUI stationHealthEmptyLabel;
    readonly TextMeshProUGUI[] stationHealthStationLabels = new TextMeshProUGUI[3];
    readonly TextMeshProUGUI[,] stationHealthValueLabels = new TextMeshProUGUI[3, 4];
    Transform systemEfficiencyDetailsRow;
    readonly Button[] systemEfficiencyButtons = new Button[4];
    readonly TextMeshProUGUI[] systemEfficiencyButtonLabels = new TextMeshProUGUI[4];
    int expandedSystemEfficiencyState = -1;
    float nextSystemEfficiencyRefresh;
    Button flowExpandButton;
    Button recipePreviewVisibilityButton;
    bool displayedShiftInProgress;
    bool hasDisplayedEmployeeList;
    int displayedEmployeeListSignature;
    TextMeshProUGUI flowExpandArrowLabel;
    TextMeshProUGUI flowHeaderLabel;
    bool flowExpanded = true;
    bool flowSectionNeedsTheme;
    bool flowRefreshRequested;
    readonly HashSet<StationNode> efficiencyStations = new HashSet<StationNode>();
    readonly List<StationHealthEntry> leastEfficientStations = new List<StationHealthEntry>(3);
    readonly float[] efficiencyExact = new float[4];
    readonly float[] efficiencyRemainders = new float[4];
    readonly int[] efficiencyPercents = new int[4];
    readonly float[] stationHealthRemainders = new float[4];
    readonly int[] stationHealthPercents = new int[4];
    readonly int[] displayedEfficiencyPercents = { -1, -1, -1, -1 };
    static readonly string[] EfficiencyNames = { "WORKING", "BLOCKED", "STARVED", "IDLE" };
    static readonly string[] EfficiencyColorHex = { "#55C9A5", "#E27676", "#E2B455", "#B7BEC5" };
    readonly List<ProductionFlowPlan> displayedTabFlows = new List<ProductionFlowPlan>();
    readonly List<string> displayedTabKeys = new List<string>();
    readonly List<Button> displayedTabButtons = new List<Button>();
    int displayedSelectedTab = -1;

    void OnEnable()
    {
        KitchenEmployee.WorkerAssignmentsChanged += OnWorkerAssignmentsChanged;
        if (MilestoneProgressManager.Instance != null)
            MilestoneProgressManager.Instance.OnMilestonesChanged += Refresh;
        if (ResearchProgressManager.Instance != null)
            ResearchProgressManager.Instance.Changed += Refresh;
        Refresh();
        displayedShiftInProgress = GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress;
        nextSystemEfficiencyRefresh = Time.unscaledTime + 0.5f;
        PurchaseUndoFooter.RemoveFromPanel(transform);
    }

    void OnDisable()
    {
        KitchenEmployee.WorkerAssignmentsChanged -= OnWorkerAssignmentsChanged;
        if (MilestoneProgressManager.Instance != null)
            MilestoneProgressManager.Instance.OnMilestonesChanged -= Refresh;
        if (ResearchProgressManager.Instance != null)
            ResearchProgressManager.Instance.Changed -= Refresh;
        // Leaving the Workers/Flows UI is an explicit flow deselection. Ordinary
        // world clicks are handled separately and keep the selected route pinned.
        WorkerAssignmentLinkVisuals.ClearFocusedFlow();
    }

    void Update()
    {
        if (flowRefreshRequested)
        {
            flowRefreshRequested = false;
            RefreshFlowSection();
        }
        UpdateRecipePreviewVisibilityButton();

        bool shiftInProgress = GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress;
        if (shiftInProgress != displayedShiftInProgress)
        {
            displayedShiftInProgress = shiftInProgress;
            Refresh();
        }
        if (systemEfficiencyRoot == null || !systemEfficiencyRoot.gameObject.activeInHierarchy
            || Time.unscaledTime < nextSystemEfficiencyRefresh)
            return;
        nextSystemEfficiencyRefresh = Time.unscaledTime + 0.5f;
        RefreshSystemEfficiency();
    }

    void OnWorkerAssignmentsChanged()
    {
        flowRefreshRequested = true;
    }

    void EnsureRefs()
    {
        if (production == null)
            production = ProductionManager.Instance != null ? ProductionManager.Instance : FindObjectOfType<ProductionManager>();

        if (countText == null)
        {
            var t = transform.Find("CountText") ?? transform.Find("HeaderBar/CountText");
            if (t != null) countText = t.GetComponent<TextMeshProUGUI>();
        }
        if (costText == null)
        {
            var t = transform.Find("CostText") ?? transform.Find("HeaderBar/CostText");
            if (t != null) costText = t.GetComponent<TextMeshProUGUI>();
        }
        if (hireButton == null)
        {
            var t = transform.Find("HireButton") ?? transform.Find("HeaderBar/HireButton");
            if (t != null) hireButton = t.GetComponent<Button>();
        }
        if (hintText == null)
        {
            var t = transform.Find("HintText");
            if (t != null) hintText = t.GetComponent<TextMeshProUGUI>();
        }

        if (hireButton != null && !listenerAdded)
        {
            hireButton.onClick.AddListener(OnHireClicked);
            listenerAdded = true;
        }
    }

    void ApplyCleanLayout()
    {
        if (layoutApplied) return;
        layoutApplied = true;

        var panelImage = GetComponent<Image>();
        if (panelImage != null)
        {
            panelImage.color = Color.clear;
            panelImage.raycastTarget = true;
            if (panelImage.GetComponent<GameUIThemeStyled>() == null)
                panelImage.gameObject.AddComponent<GameUIThemeStyled>();
        }

        var title = transform.Find("Title") as RectTransform;
        if (title != null)
        {
            title.gameObject.SetActive(false);
            title.anchorMin = new Vector2(0f, 1f);
            title.anchorMax = new Vector2(1f, 1f);
            title.pivot = new Vector2(0.5f, 1f);
            title.anchoredPosition = new Vector2(0f, -8f);
            title.sizeDelta = new Vector2(-24f, 24f);
            var titleTmp = title.GetComponent<TextMeshProUGUI>();
            if (titleTmp != null)
            {
                titleTmp.alignment = TextAlignmentOptions.Center;
                titleTmp.fontSize = 18;
            }
        }

        Transform header = transform.Find("HeaderBar");
        if (header == null)
        {
            var headerGo = new GameObject("HeaderBar", typeof(RectTransform));
            headerGo.transform.SetParent(transform, false);
            header = headerGo.transform;
        }

        var headerRt = (RectTransform)header;
        headerRt.anchorMin = new Vector2(0f, 1f);
        headerRt.anchorMax = new Vector2(1f, 1f);
        headerRt.pivot = new Vector2(0.5f, 1f);
        headerRt.anchoredPosition = new Vector2(0f, -4f);
        headerRt.sizeDelta = new Vector2(-24f, 36f);

        var headerImg = header.GetComponent<Image>();
        if (headerImg == null) headerImg = header.gameObject.AddComponent<Image>();
        headerImg.color = Color.clear;
        headerImg.raycastTarget = false;
        if (headerImg.GetComponent<GameUIThemeStyled>() == null)
            headerImg.gameObject.AddComponent<GameUIThemeStyled>();

        var hlg = header.GetComponent<HorizontalLayoutGroup>();
        if (hlg == null) hlg = header.gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.padding = new RectOffset(10, 10, 4, 4);
        hlg.spacing = 8;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;

        if (countText != null)
        {
            countText.transform.SetParent(header, false);
            countText.text = string.Empty;
            var le = countText.GetComponent<LayoutElement>();
            if (le == null) le = countText.gameObject.AddComponent<LayoutElement>();
            le.minWidth = 90;
            le.flexibleWidth = 1;
            countText.alignment = TextAlignmentOptions.Left;
            countText.fontSize = 14;
            countText.raycastTarget = false;
        }

        if (costText != null)
        {
            costText.transform.SetParent(header, false);
            var le = costText.GetComponent<LayoutElement>();
            if (le == null) le = costText.gameObject.AddComponent<LayoutElement>();
            le.minWidth = 80;
            le.preferredWidth = 90;
            costText.alignment = TextAlignmentOptions.Center;
            costText.fontSize = 14;
            costText.color = new Color(0.85f, 0.88f, 0.75f, 1f);
            costText.raycastTarget = false;
        }

        if (hireButton != null)
        {
            hireButton.transform.SetParent(header, false);
            var le = hireButton.GetComponent<LayoutElement>();
            if (le == null) le = hireButton.gameObject.AddComponent<LayoutElement>();
            le.minWidth = 110;
            le.preferredWidth = 118;
            le.minHeight = 28;
            var img = hireButton.GetComponent<Image>();
            if (img != null) img.color = new Color(0.3f, 0.48f, 0.36f, 1f);
            var label = hireButton.GetComponentInChildren<TextMeshProUGUI>();
            if (label != null)
            {
                label.text = "Hire";
                label.fontSize = 14;
            }
        }

        if (hintText != null)
            hintText.gameObject.SetActive(false);

        header.SetSiblingIndex(1);
        EnsureFlowSection();
        // Hiring belongs to the worker list section; hide the legacy top row.
        header.gameObject.SetActive(false);
    }

    void EnsureCardContainer()
    {
        if (cardContainer == null)
        {
            var existing = transform.Find("WorkerCardsScroll/Viewport/CardContainer");
            if (existing != null) cardContainer = existing;
        }

        if (cardContainer != null)
        {
            if (configuredCardContainer != cardContainer)
            {
                ConfigureCardContainer();
                FitScrollArea();
                ConfigureWorkerScroll();
                configuredCardContainer = cardContainer;
            }
            return;
        }

        var scrollGo = new GameObject("WorkerCardsScroll", typeof(RectTransform));
        scrollGo.transform.SetParent(transform, false);

        var scroll = scrollGo.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        GameUITheme.ConfigureScroll(scroll);
        workerCardsScroll = scroll;

        var scrollBg = scrollGo.AddComponent<Image>();
        scrollBg.color = Color.clear;
        scrollBg.raycastTarget = true;
        scrollBg.gameObject.AddComponent<GameUIThemeStyled>();
        scrollGo.AddComponent<ScrollRectWheelBlocker>().scrollRect = scroll;

        var viewport = new GameObject("Viewport", typeof(RectTransform));
        viewport.transform.SetParent(scrollGo.transform, false);
        var vpRect = (RectTransform)viewport.transform;
        vpRect.anchorMin = Vector2.zero;
        vpRect.anchorMax = Vector2.one;
        vpRect.offsetMin = Vector2.zero;
        vpRect.offsetMax = Vector2.zero;
        var viewportImage = viewport.AddComponent<Image>();
        viewportImage.color = new Color(1f, 1f, 1f, 0.02f);
        viewportImage.raycastTarget = true;
        viewport.GetComponent<CanvasRenderer>().cullTransparentMesh = false;
        viewportImage.gameObject.AddComponent<GameUIThemeStyled>();
        var viewportMask = viewport.AddComponent<Mask>();
        viewportMask.showMaskGraphic = false;

        var content = new GameObject("CardContainer", typeof(RectTransform));
        content.transform.SetParent(viewport.transform, false);
        var contentRect = (RectTransform)content.transform;
        contentRect.anchorMin = new Vector2(0, 1f);
        contentRect.anchorMax = Vector2.one;
        contentRect.pivot = new Vector2(0.5f, 1f);
        contentRect.offsetMin = Vector2.zero;
        contentRect.offsetMax = Vector2.zero;
        content.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        var vlg = content.AddComponent<VerticalLayoutGroup>();
        vlg.spacing = 6;
        vlg.padding = new RectOffset(2, 2, 2, 4);
        vlg.childControlHeight = true;
        vlg.childForceExpandHeight = false;
        vlg.childForceExpandWidth = true;

        scroll.viewport = vpRect;
        scroll.content = contentRect;
        cardContainer = content.transform;
        ConfigureCardContainer();
        FitScrollArea();
        ConfigureWorkerScroll();
        configuredCardContainer = cardContainer;
    }

    void ConfigureCardContainer()
    {
        if (cardContainer == null) return;

        var contentRect = cardContainer as RectTransform;
        if (contentRect != null)
        {
            contentRect.anchorMin = new Vector2(0f, 1f);
            contentRect.anchorMax = Vector2.one;
            contentRect.pivot = new Vector2(0.5f, 1f);
            contentRect.offsetMin = Vector2.zero;
            contentRect.offsetMax = Vector2.zero;
        }

        var fitter = cardContainer.GetComponent<ContentSizeFitter>();
        if (fitter == null) fitter = cardContainer.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var layout = cardContainer.GetComponent<VerticalLayoutGroup>();
        if (layout == null) layout = cardContainer.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 6f;
        layout.padding = new RectOffset(10, 10, 8, 10);
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        Image sectionBackground = cardContainer.GetComponent<Image>();
        if (sectionBackground == null) sectionBackground = cardContainer.gameObject.AddComponent<Image>();
        sectionBackground.color = new Color(0.14f, 0.15f, 0.2f, 0.95f);
        sectionBackground.raycastTarget = false;
    }

    void ConfigureWorkerScroll()
    {
        if (workerCardsScroll == null)
        {
            var existing = transform.Find("WorkerCardsScroll");
            if (existing != null)
                workerCardsScroll = existing.GetComponent<ScrollRect>();
        }
        if (workerCardsScroll == null) return;
        workerCardsScroll.horizontal = false;
        workerCardsScroll.vertical = true;
        workerCardsScroll.movementType = ScrollRect.MovementType.Clamped;
        GameUITheme.ConfigureScroll(workerCardsScroll);
        workerCardsScroll.inertia = true;
        workerCardsScroll.decelerationRate = 0.135f;

        var scrollImage = workerCardsScroll.GetComponent<Image>();
        if (scrollImage != null)
        {
            scrollImage.color = Color.clear;
            scrollImage.raycastTarget = true;
            if (scrollImage.GetComponent<GameUIThemeStyled>() == null)
                scrollImage.gameObject.AddComponent<GameUIThemeStyled>();
        }

        var existingViewportImage = workerCardsScroll.viewport != null
            ? workerCardsScroll.viewport.GetComponent<Image>() : null;
        if (workerCardsScroll.viewport != null)
        {
            var rectMask = workerCardsScroll.viewport.GetComponent<RectMask2D>();
            if (rectMask != null) Destroy(rectMask);
            var viewportMask = workerCardsScroll.viewport.GetComponent<Mask>();
            if (viewportMask == null) viewportMask = workerCardsScroll.viewport.gameObject.AddComponent<Mask>();
            viewportMask.showMaskGraphic = false;
        }
        if (existingViewportImage != null)
        {
            existingViewportImage.color = new Color(1f, 1f, 1f, 0.02f);
            existingViewportImage.raycastTarget = true;
            var viewportRenderer = existingViewportImage.GetComponent<CanvasRenderer>();
            if (viewportRenderer != null) viewportRenderer.cullTransparentMesh = false;
            if (existingViewportImage.GetComponent<GameUIThemeStyled>() == null)
                existingViewportImage.gameObject.AddComponent<GameUIThemeStyled>();
        }
    }

    void FitScrollArea(bool rebuildFlowLayout = true)
    {
        var scroll = transform.Find("WorkerCardsScroll") as RectTransform;
        if (scroll == null && cardContainer != null)
            scroll = cardContainer.parent != null && cardContainer.parent.parent != null
                ? cardContainer.parent.parent as RectTransform
                : null;
        if (scroll == null) return;

        float topInset = 310f;
        if (flowPanel != null)
        {
            if (rebuildFlowLayout) LayoutRebuilder.ForceRebuildLayoutImmediate(flowPanel);
            float panelHeight = Mathf.Max(44f, flowPanel.rect.height);
            // The parent tab content already starts below the Business tabs.
            // Keep only a small gap between the flow card and worker list.
            topInset = 8f + panelHeight + 8f;
        }

        scroll.anchorMin = new Vector2(0f, 0f);
        scroll.anchorMax = Vector2.one;
        scroll.offsetMin = new Vector2(12f, 12f);
        scroll.offsetMax = new Vector2(-12f, -topInset);
        PurchaseUndoFooter.RemoveFromPanel(transform);
        scroll.SetAsLastSibling();
    }

    void OnHireClicked()
    {
        if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress) return;
        if (production == null)
        {
            production = FindObjectOfType<ProductionManager>();
            if (production == null) return;
        }
        KitchenEmployee hired = production.HireWorker();
        Refresh();
        if (hired != null) OnboardingTutorial.NotifyWorkerHired();
    }

    void SetHireButtonLabel(string label)
    {
        if (hireButton == null) return;
        TextMeshProUGUI hireLabel = hireButton.GetComponentInChildren<TextMeshProUGUI>(true);
        if (hireLabel != null) hireLabel.text = label;
    }

    void EnsureFlowSection()
    {
        if (flowPanel != null) return;
        var existing = transform.Find("FlowPathPanel") as RectTransform;
        // Rebuild outdated panels so economics/layout fixes apply.
        if (existing != null && existing.Find("LayoutV19") == null)
        {
            Destroy(existing.gameObject);
            existing = null;
            flowPanel = null;
        }

        if (existing != null)
        {
            flowSectionNeedsTheme = true;
            flowPanel = existing;
            productionFlowsPanel = existing.Find("ProductionFlowsPanel");
            flowListRow = productionFlowsPanel != null
                ? productionFlowsPanel.Find("FlowListRow") : existing.Find("FlowListRow");
            BindFlowTabScroller(flowListRow);
            stepRow = existing.Find("StepRow");
            workerRow = productionFlowsPanel != null
                ? productionFlowsPanel.Find("WorkerRow") : existing.Find("WorkerRow");
            if (workerRow != null) workerRow.gameObject.SetActive(false);
            BindFlowHeader(productionFlowsPanel != null ? productionFlowsPanel : existing);
            flowStatus = existing.Find("EconomicsPanel/FlowStats")?.GetComponent<TextMeshProUGUI>()
                ?? existing.Find("FlowStats")?.GetComponent<TextMeshProUGUI>()
                ?? existing.Find("Status")?.GetComponent<TextMeshProUGUI>();
            BindSystemEfficiencyBar(existing.Find("EconomicsPanel/SystemEfficiency"));
            LayoutFlowPanel();
            return;
        }

        var go = new GameObject("FlowPathPanel", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(transform, false);
        flowSectionNeedsTheme = true;
        flowPanel = go.GetComponent<RectTransform>();
        var bg = go.GetComponent<Image>();
        bg.color = Color.clear;
        bg.raycastTarget = false;

        // Version marker — presence means this panel has the cleaned layout.
        var version = new GameObject("LayoutV19", typeof(RectTransform), typeof(LayoutElement));
        version.transform.SetParent(flowPanel, false);
        var versionLe = version.GetComponent<LayoutElement>();
        versionLe.ignoreLayout = true;
        versionLe.minHeight = 0;
        versionLe.preferredHeight = 0;

        var vlg = go.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(0, 0, 0, 0);
        vlg.spacing = 8;
        vlg.childAlignment = TextAnchor.UpperLeft;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        var fitter = go.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        productionFlowsPanel = BuildSectionCard(flowPanel, "ProductionFlowsPanel");
        BuildFlowHeader(productionFlowsPanel);

        flowListRow = MakeRow(productionFlowsPanel, "FlowListRow", 38);
        BuildFlowTabScroller(flowListRow);
        // The route already appears in-world when the flow is selected. Repeating
        // every station connection here consumes most of the card without adding
        // another decision, so keep the panel focused on flow selection and economics.
        stepRow = null;
        BuildEconomicsPanel(flowPanel);

        LayoutFlowPanel();
        var header = transform.Find("HeaderBar");
        if (header != null)
            flowPanel.SetSiblingIndex(header.GetSiblingIndex() + 1);
    }

    Transform BuildSectionCard(Transform parent, string name)
    {
        var card = new GameObject(name, typeof(RectTransform), typeof(Image),
            typeof(VerticalLayoutGroup), typeof(LayoutElement), typeof(ContentSizeFitter));
        card.transform.SetParent(parent, false);
        card.GetComponent<Image>().color = new Color(0.14f, 0.15f, 0.2f, 0.95f);
        card.GetComponent<Image>().raycastTarget = false;
        LayoutElement size = card.GetComponent<LayoutElement>();
        size.flexibleWidth = 1f;
        ContentSizeFitter fitter = card.GetComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        VerticalLayoutGroup layout = card.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(10, 10, 8, 10);
        layout.spacing = 5f;
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        return card.transform;
    }

    void BuildFlowHeader(Transform parent)
    {
        var header = MakeRow(parent, "FlowHeader", 36);
        flowHeaderLabel = MakeLabel(header, "Production Flows", 18,
            new Color(0.94f, 0.76f, 0.34f, 1f), 30);
        flowHeaderLabel.fontStyle = FontStyles.Bold;
        var headerLayout = flowHeaderLabel.GetComponent<LayoutElement>();
        if (headerLayout != null)
        {
            headerLayout.minWidth = 130f;
            headerLayout.flexibleWidth = 1f;
        }
        flowHeaderLabel.text = "Flows · Drag to link";
        UpdateFlowHeader();
        recipePreviewVisibilityButton = MakeChip(header, "Show Item Previews", 132f);
        recipePreviewVisibilityButton.gameObject.name = "ToggleItemPreviews";
        recipePreviewVisibilityButton.onClick.AddListener(() =>
        {
            WorkerAssignmentLinkVisuals.ToggleRecipePreviewVisibility();
            UpdateRecipePreviewVisibilityButton();
            Sfx.Play(SfxId.UiClick);
        });
        UpdateRecipePreviewVisibilityButton();
    }

    void BuildFlowTabScroller(Transform row)
    {
        if (row == null) return;
        var scrollGo = new GameObject("FlowTabsScroll", typeof(RectTransform),
            typeof(Image), typeof(Mask), typeof(ScrollRect), typeof(LayoutElement));
        scrollGo.transform.SetParent(row, false);
        scrollGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.12f);
        scrollGo.GetComponent<Mask>().showMaskGraphic = false;
        LayoutElement scrollLayout = scrollGo.GetComponent<LayoutElement>();
        scrollLayout.minWidth = 72f;
        scrollLayout.flexibleWidth = 1f;
        scrollLayout.minHeight = 32f;
        scrollLayout.preferredHeight = 32f;

        RectTransform viewport = (RectTransform)scrollGo.transform;
        var content = new GameObject("FlowTabsContent", typeof(RectTransform),
            typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
        content.transform.SetParent(viewport, false);
        RectTransform contentRect = (RectTransform)content.transform;
        contentRect.anchorMin = new Vector2(0f, 0f);
        contentRect.anchorMax = new Vector2(0f, 1f);
        contentRect.pivot = new Vector2(0f, 0.5f);
        contentRect.anchoredPosition = Vector2.zero;
        contentRect.sizeDelta = Vector2.zero;
        HorizontalLayoutGroup contentLayout = content.GetComponent<HorizontalLayoutGroup>();
        contentLayout.spacing = 4f;
        contentLayout.childAlignment = TextAnchor.MiddleLeft;
        contentLayout.childControlWidth = true;
        contentLayout.childControlHeight = true;
        contentLayout.childForceExpandWidth = false;
        contentLayout.childForceExpandHeight = true;
        ContentSizeFitter contentFitter = content.GetComponent<ContentSizeFitter>();
        contentFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        contentFitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;

        flowTabsScroll = scrollGo.GetComponent<ScrollRect>();
        flowTabsScroll.content = contentRect;
        flowTabsScroll.viewport = viewport;
        flowTabsScroll.horizontal = true;
        flowTabsScroll.vertical = false;
        flowTabsScroll.movementType = ScrollRect.MovementType.Clamped;
        flowTabsScroll.inertia = true;
        flowTabsScroll.decelerationRate = 0.135f;

        flowTabsContent = content.transform;
    }

    void BindFlowTabScroller(Transform row)
    {
        if (row == null) return;
        Transform scrollRoot = row.Find("FlowTabsScroll");
        if (scrollRoot == null) return;
        flowTabsScroll = scrollRoot.GetComponent<ScrollRect>();
        flowTabsContent = scrollRoot.Find("FlowTabsContent");
    }

    void BindFlowHeader(Transform root)
    {
        Transform header = root != null ? root.Find("FlowHeader") : null;
        if (header == null) return;
        flowExpandButton = header.Find("ExpandFlow")?.GetComponent<Button>();
        flowExpandArrowLabel = flowExpandButton != null
            ? flowExpandButton.GetComponentInChildren<TextMeshProUGUI>(true)
            : null;
        flowHeaderLabel = header.Find("Label")?.GetComponent<TextMeshProUGUI>();
        recipePreviewVisibilityButton = header.Find("ToggleItemPreviews")?.GetComponent<Button>();
        if (recipePreviewVisibilityButton != null)
        {
            recipePreviewVisibilityButton.onClick.RemoveAllListeners();
            recipePreviewVisibilityButton.onClick.AddListener(() =>
            {
                WorkerAssignmentLinkVisuals.ToggleRecipePreviewVisibility();
                UpdateRecipePreviewVisibilityButton();
                Sfx.Play(SfxId.UiClick);
            });
        }
        WireFlowExpandButton();
        UpdateFlowHeader();
        ApplyFlowExpandedState();
        UpdateRecipePreviewVisibilityButton();
    }

    void UpdateRecipePreviewVisibilityButton()
    {
        if (recipePreviewVisibilityButton == null) return;
        TextMeshProUGUI label = recipePreviewVisibilityButton.GetComponentInChildren<TextMeshProUGUI>(true);
        if (label != null)
            label.text = WorkerAssignmentLinkVisuals.AreAllRecipePreviewsForcedVisible
                ? "AUTO-HIDE COMPLETE" : "SHOW ALL PREVIEWS";
        recipePreviewVisibilityButton.interactable = WorkerAssignmentLinkVisuals.Instance != null;
    }

    void WireFlowExpandButton()
    {
        if (flowExpandButton == null) return;
        flowExpandButton.onClick.RemoveListener(ToggleFlowExpanded);
        flowExpandButton.onClick.AddListener(ToggleFlowExpanded);
    }

    void ToggleFlowExpanded()
    {
        flowExpanded = !flowExpanded;
        ApplyFlowExpandedState();
        Sfx.Play(SfxId.UiClick);
    }

    void ApplyFlowExpandedState()
    {
        if (flowPanel == null) return;
        for (int i = 0; i < flowPanel.childCount; i++)
        {
            Transform child = flowPanel.GetChild(i);
            if (child.name.StartsWith("LayoutV") || child.name == "FlowHeader") continue;
            child.gameObject.SetActive(flowExpanded);
        }

        if (flowExpandArrowLabel != null)
        {
            flowExpandArrowLabel.text = ">";
            flowExpandArrowLabel.rectTransform.localEulerAngles = flowExpanded
                ? new Vector3(0f, 0f, -90f)
                : Vector3.zero;
        }

        LayoutFlowPanel();
    }

    void UpdateFlowHeader()
    {
        if (flowHeaderLabel == null) return;
        flowHeaderLabel.text = "Flows  ·  Drag to link";
        flowHeaderLabel.enableAutoSizing = true;
        flowHeaderLabel.fontSizeMin = 14f;
        flowHeaderLabel.fontSizeMax = 18f;
        flowHeaderLabel.textWrappingMode = TextWrappingModes.NoWrap;
        flowHeaderLabel.overflowMode = TextOverflowModes.Truncate;
    }

    void BuildEconomicsPanel(Transform parent)
    {
        var panel = new GameObject("EconomicsPanel", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(parent, false);
        panel.GetComponent<Image>().color = new Color(0.11f, 0.12f, 0.16f, 0.98f);
        var panelLe = panel.AddComponent<LayoutElement>();
        panelLe.minHeight = 80;
        panelLe.flexibleWidth = 1;

        var panelFitter = panel.AddComponent<ContentSizeFitter>();
        panelFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        panelFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var panelVlg = panel.AddComponent<VerticalLayoutGroup>();
        panelVlg.padding = new RectOffset(10, 10, 8, 8);
        panelVlg.spacing = 3;
        panelVlg.childAlignment = TextAnchor.UpperLeft;
        panelVlg.childControlWidth = true;
        panelVlg.childControlHeight = true;
        panelVlg.childForceExpandWidth = true;
        panelVlg.childForceExpandHeight = false;

        var heading = MakeLabel(panel.transform, "Flow Performance", 16f,
            new Color(0.94f, 0.76f, 0.34f, 1f), 24f);
        heading.fontStyle = FontStyles.Bold;
        heading.gameObject.name = "CapacityHeading";

        var statusGo = new GameObject("FlowStats", typeof(RectTransform));
        statusGo.transform.SetParent(panel.transform, false);
        flowStatus = statusGo.AddComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) flowStatus.font = TMP_Settings.defaultFontAsset;
        flowStatus.fontSize = 14;
        flowStatus.color = new Color(0.9f, 0.92f, 0.96f, 1f);
        flowStatus.alignment = TextAlignmentOptions.TopLeft;
        flowStatus.textWrappingMode = TextWrappingModes.Normal;
        flowStatus.lineSpacing = 1f;
        flowStatus.raycastTarget = false;
        var statusLe = statusGo.AddComponent<LayoutElement>();
        statusLe.minHeight = 22;
        statusLe.flexibleWidth = 1;
        var statusFitter = statusGo.AddComponent<ContentSizeFitter>();
        statusFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        statusFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        BuildSystemEfficiencyBar(panel.transform);
    }

    void BuildSystemEfficiencyBar(Transform parent)
    {
        var root = new GameObject("SystemEfficiency", typeof(RectTransform),
            typeof(VerticalLayoutGroup), typeof(LayoutElement), typeof(ContentSizeFitter));
        root.transform.SetParent(parent, false);
        LayoutElement rootSize = root.GetComponent<LayoutElement>();
        rootSize.flexibleWidth = 1f;
        ContentSizeFitter rootFitter = root.GetComponent<ContentSizeFitter>();
        rootFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        rootFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        VerticalLayoutGroup rootLayout = root.GetComponent<VerticalLayoutGroup>();
        rootLayout.spacing = 2f;
        rootLayout.padding = new RectOffset(0, 0, 0, 0);
        rootLayout.childAlignment = TextAnchor.UpperLeft;
        rootLayout.childControlWidth = true;
        rootLayout.childControlHeight = true;
        rootLayout.childForceExpandWidth = true;
        rootLayout.childForceExpandHeight = false;

        var row = new GameObject("StateButtons", typeof(RectTransform),
            typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        row.transform.SetParent(root.transform, false);
        systemEfficiencyDetailsRow = row.transform;
        LayoutElement rowSize = row.GetComponent<LayoutElement>();
        rowSize.minHeight = 34f;
        rowSize.preferredHeight = 34f;
        HorizontalLayoutGroup rowLayout = row.GetComponent<HorizontalLayoutGroup>();
        rowLayout.spacing = 4f;
        rowLayout.childAlignment = TextAnchor.MiddleCenter;
        rowLayout.childControlWidth = true;
        rowLayout.childControlHeight = true;
        rowLayout.childForceExpandWidth = true;
        rowLayout.childForceExpandHeight = false;
        row.SetActive(true);

        for (int i = 0; i < systemEfficiencyButtons.Length; i++)
        {
            int category = i;
            var buttonObject = new GameObject("StateButton" + i,
                typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            buttonObject.transform.SetParent(row.transform, false);
            Image buttonImage = buttonObject.GetComponent<Image>();
            buttonImage.color = GameUITheme.Charcoal;
            Button button = buttonObject.GetComponent<Button>();
            button.targetGraphic = buttonImage;
            LayoutElement buttonSize = buttonObject.GetComponent<LayoutElement>();
            buttonSize.minWidth = 66f;
            buttonSize.flexibleWidth = 1f;
            buttonSize.minHeight = 34f;
            buttonSize.preferredHeight = 34f;

            var labelObject = new GameObject("Label", typeof(RectTransform),
                typeof(TextMeshProUGUI));
            labelObject.transform.SetParent(buttonObject.transform, false);
            RectTransform labelRect = (RectTransform)labelObject.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(2f, 1f);
            labelRect.offsetMax = new Vector2(-2f, -1f);
            TextMeshProUGUI label = labelObject.GetComponent<TextMeshProUGUI>();
            label.fontSize = 12f;
            label.enableAutoSizing = true;
            label.fontSizeMin = 10f;
            label.fontSizeMax = 13f;
            label.text = EfficiencyNames[i] + "  0%";
            label.gameObject.AddComponent<GameUIThemeStyled>();
            label.color = ColorUtility.TryParseHtmlString(EfficiencyColorHex[i], out Color parsed)
                ? parsed : Color.white;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.alignment = TextAlignmentOptions.Center;
            label.fontStyle = FontStyles.Bold;
            label.raycastTarget = false;
            if (TMP_Settings.defaultFontAsset != null) label.font = TMP_Settings.defaultFontAsset;
            systemEfficiencyButtons[i] = button;
            systemEfficiencyButtonLabels[i] = label;
            button.onClick.AddListener(() => ToggleSystemEfficiencyExplanation(category));
        }

        BuildStationHealthTable(root.transform);

        var explanationObject = new GameObject("StateExplanation", typeof(RectTransform),
            typeof(TextMeshProUGUI), typeof(LayoutElement));
        explanationObject.transform.SetParent(root.transform, false);
        systemEfficiencyExplanation = explanationObject.GetComponent<TextMeshProUGUI>();
        systemEfficiencyExplanation.fontSize = 12f;
        systemEfficiencyExplanation.textWrappingMode = TextWrappingModes.Normal;
        systemEfficiencyExplanation.alignment = TextAlignmentOptions.Center;
        systemEfficiencyExplanation.color = GameUITheme.TextPrimary;
        systemEfficiencyExplanation.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null)
            systemEfficiencyExplanation.font = TMP_Settings.defaultFontAsset;
        LayoutElement explanationSize = explanationObject.GetComponent<LayoutElement>();
        explanationSize.minHeight = 0f;
        explanationSize.preferredHeight = 0f;
        explanationObject.SetActive(false);
        BindSystemEfficiencyBar(root.transform);
    }

    void BuildStationHealthTable(Transform parent)
    {
        var tableObject = new GameObject("StationHealthTable", typeof(RectTransform),
            typeof(VerticalLayoutGroup), typeof(LayoutElement), typeof(ContentSizeFitter));
        tableObject.transform.SetParent(parent, false);
        stationHealthTable = tableObject.transform;
        LayoutElement tableSize = tableObject.GetComponent<LayoutElement>();
        tableSize.flexibleWidth = 1f;
        VerticalLayoutGroup tableLayout = tableObject.GetComponent<VerticalLayoutGroup>();
        tableLayout.spacing = 1f;
        tableLayout.childAlignment = TextAnchor.UpperLeft;
        tableLayout.childControlWidth = true;
        tableLayout.childControlHeight = true;
        tableLayout.childForceExpandWidth = true;
        tableLayout.childForceExpandHeight = false;
        ContentSizeFitter tableFitter = tableObject.GetComponent<ContentSizeFitter>();
        tableFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        tableFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        TextMeshProUGUI title = MakeLabel(tableObject.transform, "Lowest working share", 12f,
            new Color(0.94f, 0.76f, 0.34f, 1f), 18f);
        title.fontStyle = FontStyles.Bold;

        stationHealthHeaderRow = CreateStationHealthRow(tableObject.transform,
            "StationHealthHeader", 18f, false);
        TextMeshProUGUI stationHeader = CreateStationHealthCell(stationHealthHeaderRow, "Station", 132f,
            GameUITheme.TextSecondary, TextAlignmentOptions.MidlineLeft, true);
        stationHeader.GetComponent<LayoutElement>().flexibleWidth = 1f;
        CreateStationHealthCell(stationHealthHeaderRow, "Work", 58f,
            GameUITheme.TextSecondary, TextAlignmentOptions.Center, true);
        CreateStationHealthCell(stationHealthHeaderRow, "Block", 58f,
            GameUITheme.TextSecondary, TextAlignmentOptions.Center, true);
        CreateStationHealthCell(stationHealthHeaderRow, "Starved", 58f,
            GameUITheme.TextSecondary, TextAlignmentOptions.Center, true);
        CreateStationHealthCell(stationHealthHeaderRow, "Idle", 58f,
            GameUITheme.TextSecondary, TextAlignmentOptions.Center, true);

        stationHealthEmptyLabel = MakeLabel(tableObject.transform, "No station data yet.", 11f,
            GameUITheme.TextSecondary, 20f);
        stationHealthEmptyLabel.gameObject.name = "NoStationData";

        Color[] colors =
        {
            new Color(0.33f, 0.79f, 0.65f, 1f),
            new Color(0.89f, 0.46f, 0.46f, 1f),
            new Color(0.89f, 0.71f, 0.33f, 1f),
            new Color(0.72f, 0.76f, 0.81f, 1f)
        };
        for (int i = 0; i < 3; i++)
        {
            Transform row = CreateStationHealthRow(tableObject.transform,
                "StationHealthRow" + i, 22f, true);
            stationHealthStationLabels[i] = CreateStationHealthCell(row, "", 132f,
                GameUITheme.TextPrimary, TextAlignmentOptions.MidlineLeft, false);
            stationHealthStationLabels[i].GetComponent<LayoutElement>().flexibleWidth = 1f;
            for (int column = 0; column < 4; column++)
                stationHealthValueLabels[i, column] = CreateStationHealthCell(row, "0%", 58f,
                    colors[column], TextAlignmentOptions.Center, false);
            row.gameObject.SetActive(false);
        }
    }

    Transform CreateStationHealthRow(Transform parent, string name, float height, bool shaded)
    {
        var row = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup),
            typeof(LayoutElement), typeof(Image));
        row.transform.SetParent(parent, false);
        Image background = row.GetComponent<Image>();
        background.color = shaded ? new Color(1f, 1f, 1f, 0.035f) : Color.clear;
        background.raycastTarget = false;
        LayoutElement size = row.GetComponent<LayoutElement>();
        size.minHeight = size.preferredHeight = height;
        HorizontalLayoutGroup layout = row.GetComponent<HorizontalLayoutGroup>();
        layout.spacing = 2f;
        layout.padding = new RectOffset(2, 2, 0, 0);
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        return row.transform;
    }

    TextMeshProUGUI CreateStationHealthCell(Transform parent, string value, float width,
        Color color, TextAlignmentOptions alignment, bool header)
    {
        var cellObject = new GameObject("Cell", typeof(RectTransform),
            typeof(TextMeshProUGUI), typeof(LayoutElement));
        cellObject.transform.SetParent(parent, false);
        TextMeshProUGUI label = cellObject.GetComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) label.font = TMP_Settings.defaultFontAsset;
        label.text = value;
        label.fontSize = header ? 10f : 11f;
        label.enableAutoSizing = true;
        label.fontSizeMin = 9f;
        label.fontSizeMax = header ? 10f : 11f;
        label.fontStyle = header ? FontStyles.Bold : FontStyles.Normal;
        label.color = color;
        label.alignment = alignment;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Truncate;
        label.raycastTarget = false;
        LayoutElement size = cellObject.GetComponent<LayoutElement>();
        size.minWidth = width;
        size.preferredWidth = width;
        size.flexibleWidth = 0f;
        size.minHeight = header ? 18f : 22f;
        size.preferredHeight = size.minHeight;
        return label;
    }

    void BindSystemEfficiencyBar(Transform root)
    {
        systemEfficiencyRoot = root;
        if (root == null) return;
        for (int i = 0; i < displayedEfficiencyPercents.Length; i++)
            displayedEfficiencyPercents[i] = -1;
        stationHealthTable = root.Find("StationHealthTable");
        stationHealthHeaderRow = stationHealthTable != null
            ? stationHealthTable.Find("StationHealthHeader") : null;
        stationHealthEmptyLabel = stationHealthTable != null
            ? stationHealthTable.Find("NoStationData")?.GetComponent<TextMeshProUGUI>() : null;
        for (int i = 0; i < 3; i++)
        {
            Transform rowTransform = stationHealthTable != null
                ? stationHealthTable.Find("StationHealthRow" + i) : null;
            if (rowTransform == null) continue;
            stationHealthStationLabels[i] = rowTransform.GetChild(0).GetComponent<TextMeshProUGUI>();
            for (int column = 0; column < 4; column++)
                stationHealthValueLabels[i, column] = rowTransform.GetChild(column + 1)
                    .GetComponent<TextMeshProUGUI>();
        }
        systemEfficiencyExplanation = root.Find("StateExplanation")?.GetComponent<TextMeshProUGUI>();
        systemEfficiencyDetailsRow = root.Find("StateButtons");
        if (systemEfficiencyDetailsRow != null)
            systemEfficiencyDetailsRow.gameObject.SetActive(true);

        Transform oldSummary = root.Find("Summary");
        if (oldSummary != null)
        {
            if (Application.isPlaying) Destroy(oldSummary.gameObject);
            else DestroyImmediate(oldSummary.gameObject);
        }

        Transform oldDetailsButton = root.Find("EfficiencyHeader/DetailsButton");
        if (oldDetailsButton != null)
        {
            if (Application.isPlaying) Destroy(oldDetailsButton.gameObject);
            else DestroyImmediate(oldDetailsButton.gameObject);
        }
        Transform row = root.Find("StateButtons");
        for (int i = 0; i < systemEfficiencyButtons.Length; i++)
        {
            Transform buttonTransform = row != null ? row.Find("StateButton" + i) : null;
            systemEfficiencyButtons[i] = buttonTransform != null
                ? buttonTransform.GetComponent<Button>() : null;
            systemEfficiencyButtonLabels[i] = buttonTransform != null
                ? buttonTransform.Find("Label")?.GetComponent<TextMeshProUGUI>() : null;
            if (systemEfficiencyButtonLabels[i] != null)
            {
                if (systemEfficiencyButtonLabels[i].GetComponent<GameUIThemeStyled>() == null)
                    systemEfficiencyButtonLabels[i].gameObject.AddComponent<GameUIThemeStyled>();
                if (ColorUtility.TryParseHtmlString(EfficiencyColorHex[i], out Color labelColor))
                    systemEfficiencyButtonLabels[i].color = labelColor;
            }
            if (systemEfficiencyButtons[i] == null) continue;
            int category = i;
            systemEfficiencyButtons[i].onClick.RemoveAllListeners();
            systemEfficiencyButtons[i].onClick.AddListener(
                () => ToggleSystemEfficiencyExplanation(category));
        }
    }

    void ToggleSystemEfficiencyExplanation(int category)
    {
        if (systemEfficiencyExplanation == null) return;
        bool show = expandedSystemEfficiencyState != category;
        expandedSystemEfficiencyState = show ? category : -1;
        systemEfficiencyExplanation.gameObject.SetActive(show);
        if (show)
        {
            switch (category)
            {
                case 0:
                    systemEfficiencyExplanation.text = "Working: Share of tracked station time spent processing items.";
                    break;
                case 1:
                    systemEfficiencyExplanation.text = "Blocked: Share of time stations could not move work forward.";
                    break;
                case 2:
                    systemEfficiencyExplanation.text = "Starved: Share of time stations lacked required inputs.";
                    break;
                default:
                    systemEfficiencyExplanation.text = "Idle: Share of time no active work was needed.";
                    break;
            }
            LayoutElement explanationSize = systemEfficiencyExplanation.GetComponent<LayoutElement>();
            if (explanationSize != null)
                explanationSize.minHeight = explanationSize.preferredHeight = 40f;
        }
        else
        {
            LayoutElement explanationSize = systemEfficiencyExplanation.GetComponent<LayoutElement>();
            if (explanationSize != null)
                explanationSize.minHeight = explanationSize.preferredHeight = 0f;
        }
        LayoutFlowPanel();
    }

    void RefreshSystemEfficiency()
    {
        if (systemEfficiencyRoot == null || production == null) return;
        HashSet<StationNode> stations = efficiencyStations;
        stations.Clear();
        // SelectedFlow normalizes every route and allocates while doing so.
        // The recurring efficiency display only needs to read the selection.
        List<ProductionFlowPlan> flows = production.productionFlows;
        ProductionFlowPlan flow = flows != null && flows.Count > 0
            ? flows[Mathf.Clamp(production.selectedFlowIndex, 0, flows.Count - 1)] : null;
        if (flow?.stations != null)
        {
            foreach (GameObject stationObject in flow.stations)
            {
                if (stationObject == null
                    || stationObject.GetComponent<HeatLampStation>() != null
                    || stationObject.GetComponent<Register>() != null
                    || stationObject.GetComponent<FreezerStation>() != null
                    || stationObject.GetComponent<PantryStation>() != null)
                    continue;
                StationNode node = stationObject.GetComponent<StationNode>();
                if (node != null) stations.Add(node);
            }
        }

        float workingSeconds = 0f;
        float blockedSeconds = 0f;
        float starvedSeconds = 0f;
        float idleSeconds = 0f;
        leastEfficientStations.Clear();
        foreach (StationNode node in stations)
        {
            StationRuntimeMetrics metrics = node != null
                ? node.GetComponent<StationRuntimeMetrics>() : null;
            if (metrics == null) continue;
            workingSeconds += metrics.WorkingSeconds;
            blockedSeconds += metrics.BlockedSeconds;
            starvedSeconds += metrics.StarvedSeconds;
            idleSeconds += metrics.IdleSeconds;
            if (metrics.TotalSeconds > 0.01f)
                AddLeastEfficientStation(node, metrics);
        }
        RefreshStationHealthTable();

        float total = workingSeconds + blockedSeconds + starvedSeconds + idleSeconds;
        float[] exact = efficiencyExact;
        exact[0] = total > 0.001f ? workingSeconds * 100f / total : 0f;
        exact[1] = total > 0.001f ? blockedSeconds * 100f / total : 0f;
        exact[2] = total > 0.001f ? starvedSeconds * 100f / total : 0f;
        exact[3] = total > 0.001f ? idleSeconds * 100f / total : 100f;
        int[] percents = efficiencyPercents;
        float[] remainders = efficiencyRemainders;
        int assigned = 0;
        for (int i = 0; i < exact.Length; i++)
        {
            percents[i] = Mathf.FloorToInt(exact[i]);
            remainders[i] = exact[i] - percents[i];
            assigned += percents[i];
        }
        for (int left = 100 - assigned; left > 0; left--)
        {
            int largest = 0;
            for (int i = 1; i < remainders.Length; i++)
                if (remainders[i] > remainders[largest]) largest = i;
            percents[largest]++;
            remainders[largest] = -1f;
        }

        for (int i = 0; i < systemEfficiencyButtonLabels.Length; i++)
            if (systemEfficiencyButtonLabels[i] != null && displayedEfficiencyPercents[i] != percents[i])
            {
                systemEfficiencyButtonLabels[i].text = EfficiencyNames[i] + "  " + percents[i] + "%";
                displayedEfficiencyPercents[i] = percents[i];
            }
    }

    void AddLeastEfficientStation(StationNode station, StationRuntimeMetrics metrics)
    {
        if (station == null || metrics == null) return;
        StationHealthEntry entry = new StationHealthEntry
        {
            station = station,
            metrics = metrics,
            workingPercent = metrics.WorkingPercent
        };
        int insertAt = leastEfficientStations.Count;
        for (int i = 0; i < leastEfficientStations.Count; i++)
        {
            if (entry.workingPercent < leastEfficientStations[i].workingPercent)
            {
                insertAt = i;
                break;
            }
        }
        if (insertAt >= 3) return;
        leastEfficientStations.Insert(insertAt, entry);
        if (leastEfficientStations.Count > 3)
            leastEfficientStations.RemoveAt(3);
    }

    void RefreshStationHealthTable()
    {
        if (stationHealthTable == null) return;
        bool hasStations = leastEfficientStations.Count > 0;
        if (stationHealthHeaderRow != null)
            stationHealthHeaderRow.gameObject.SetActive(hasStations);
        if (stationHealthEmptyLabel != null)
            stationHealthEmptyLabel.gameObject.SetActive(!hasStations);

        for (int i = 0; i < stationHealthStationLabels.Length; i++)
        {
            Transform row = stationHealthTable.Find("StationHealthRow" + i);
            if (row != null) row.gameObject.SetActive(i < leastEfficientStations.Count);
            if (i >= leastEfficientStations.Count || stationHealthStationLabels[i] == null) continue;

            StationHealthEntry entry = leastEfficientStations[i];
            GetStationHealthPercents(entry.metrics);
            stationHealthStationLabels[i].text = entry.station.DisplayName;
            for (int column = 0; column < 4; column++)
                if (stationHealthValueLabels[i, column] != null)
                    stationHealthValueLabels[i, column].text = stationHealthPercents[column] + "%";
        }
    }

    void GetStationHealthPercents(StationRuntimeMetrics metrics)
    {
        float total = metrics != null ? metrics.TotalSeconds : 0f;
        if (total <= 0.01f)
        {
            stationHealthPercents[0] = stationHealthPercents[1] = stationHealthPercents[2] = 0;
            stationHealthPercents[3] = 100;
            return;
        }

        float[] exact = efficiencyExact;
        exact[0] = metrics.WorkingSeconds * 100f / total;
        exact[1] = metrics.BlockedSeconds * 100f / total;
        exact[2] = metrics.StarvedSeconds * 100f / total;
        exact[3] = metrics.IdleSeconds * 100f / total;
        int assigned = 0;
        for (int i = 0; i < exact.Length; i++)
        {
            stationHealthPercents[i] = Mathf.FloorToInt(exact[i]);
            stationHealthRemainders[i] = exact[i] - stationHealthPercents[i];
            assigned += stationHealthPercents[i];
        }
        for (int left = 100 - assigned; left > 0; left--)
        {
            int largest = 0;
            for (int i = 1; i < stationHealthRemainders.Length; i++)
                if (stationHealthRemainders[i] > stationHealthRemainders[largest]) largest = i;
            stationHealthPercents[largest]++;
            stationHealthRemainders[largest] = -1f;
        }
    }

    void LayoutFlowPanel()
    {
        if (flowPanel == null) return;
        flowPanel.anchorMin = new Vector2(0f, 1f);
        flowPanel.anchorMax = new Vector2(1f, 1f);
        flowPanel.pivot = new Vector2(0.5f, 1f);
        flowPanel.anchoredPosition = new Vector2(0f, -8f);
        flowPanel.sizeDelta = new Vector2(-24f, flowPanel.sizeDelta.y);

        var fitter = flowPanel.GetComponent<ContentSizeFitter>();
        if (fitter == null)
            fitter = flowPanel.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        LayoutRebuilder.ForceRebuildLayoutImmediate(flowPanel);
        FitScrollArea(rebuildFlowLayout: false);
    }

    Transform MakeRow(Transform parent, string name, float height)
    {
        var row = new GameObject(name, typeof(RectTransform));
        row.transform.SetParent(parent, false);
        var hlg = row.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = 4;
        hlg.childAlignment = TextAnchor.MiddleLeft;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;
        var le = row.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        return row.transform;
    }

    TextMeshProUGUI MakeLabel(Transform parent, string text, float size, Color color, float height)
    {
        var go = new GameObject("Label", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var tmp = go.AddComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        tmp.text = text;
        tmp.fontSize = size;
        tmp.color = color;
        tmp.alignment = TextAlignmentOptions.MidlineLeft;
        tmp.raycastTarget = false;
        var le = go.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        return tmp;
    }

    void MakeRowPrefix(Transform row, string text, float width = 62f)
    {
        var label = MakeLabel(row, text, 11f, new Color(0.62f, 0.68f, 0.78f, 1f), 24f);
        var layout = label.GetComponent<LayoutElement>();
        if (layout == null) return;
        layout.minWidth = width;
        layout.preferredWidth = width;
        layout.flexibleWidth = 0f;
    }

    Button MakeChip(Transform parent, string label, float width)
    {
        var go = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        go.GetComponent<Image>().color = HudTabColors.Idle;
        var le = go.AddComponent<LayoutElement>();
        le.minWidth = width;
        le.preferredWidth = width;
        le.flexibleWidth = 0;
        le.minHeight = 32;
        le.preferredHeight = 32;

        var textGo = new GameObject("Label", typeof(RectTransform));
        textGo.transform.SetParent(go.transform, false);
        var rt = textGo.GetComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        var tmp = textGo.AddComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        tmp.text = label;
        tmp.fontSize = 14;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = Color.white;
        tmp.raycastTarget = false;
        tmp.textWrappingMode = TextWrappingModes.NoWrap;
        tmp.overflowMode = TextOverflowModes.Truncate;
        tmp.enableAutoSizing = true;
        tmp.fontSizeMin = 11f;
        tmp.fontSizeMax = 14f;
        return go.GetComponent<Button>();
    }

    void RebuildFlowListRow()
    {
        if (flowListRow == null || flowTabsContent == null || production == null) return;

        if (production.productionFlows == null || production.productionFlows.Count == 0)
            production.EnsureProductionFlows();
        bool rebuild = displayedTabFlows.Count != production.productionFlows.Count;
        for (int i = 0; !rebuild && i < production.productionFlows.Count; i++)
        {
            ProductionFlowPlan flow = production.productionFlows[i];
            rebuild = displayedTabFlows[i] != flow
                || displayedTabKeys[i] != GetFlowTabKey(flow)
                || (flow != null && displayedTabButtons[i] == null);
        }

        if (rebuild)
        {
            for (int i = flowTabsContent.childCount - 1; i >= 0; i--)
            {
                GameObject oldTab = flowTabsContent.GetChild(i).gameObject;
                oldTab.SetActive(false);
                Destroy(oldTab);
            }
            displayedTabFlows.Clear();
            displayedTabKeys.Clear();
            displayedTabButtons.Clear();
            displayedSelectedTab = -1;
        }

        if (flowListRow.gameObject.activeSelf != flowExpanded)
            flowListRow.gameObject.SetActive(flowExpanded);
        for (int i = 0; i < production.productionFlows.Count; i++)
        {
            ProductionFlowPlan flow = production.productionFlows[i];
            if (rebuild)
            {
                displayedTabFlows.Add(flow);
                displayedTabKeys.Add(GetFlowTabKey(flow));
                displayedTabButtons.Add(null);
            }
            if (flow == null) continue;
            int index = i;
            bool selected = index == production.selectedFlowIndex;
            Button chip = displayedTabButtons[i];
            if (rebuild)
            {
                ItemDefinition output;
                string label = GetFlowTabLabel(flow, i, out output);
                chip = MakeFlowTab(flowTabsContent, label, output,
                    Mathf.Clamp(76f + label.Length * 6f, 120f, 210f));
                chip.gameObject.name = "FlowTab_" + (i + 1);
                displayedTabButtons[i] = chip;
                chip.onClick.AddListener(() =>
                {
                    if (ManagementModeController.Instance != null && ManagementModeController.Instance.IsCapturingFlow)
                        return;
                    production.SelectProductionFlow(index);
                    if (ManagementModeController.Instance != null)
                        ManagementModeController.Instance.SelectFlow(flow);
                    var cameraController = FindObjectOfType<PlayerCameraController>();
                    if (cameraController != null)
                        cameraController.PanTo(flow);
                    RefreshFlowSection();
                });
                chip.gameObject.AddComponent<WorkerFlowDropTarget>();
            }
            if (!rebuild && displayedSelectedTab == production.selectedFlowIndex) continue;
            var img = chip.GetComponent<Image>();
            GameUITheme.ApplyCompactTabButton(chip, selected);
            chip.GetComponent<WorkerFlowDropTarget>()?.Bind(this, flow, img != null ? img.color : HudTabColors.Idle);
        }
        displayedSelectedTab = production.selectedFlowIndex;

        if (rebuild && flowTabsContent is RectTransform tabsRect)
            LayoutRebuilder.ForceRebuildLayoutImmediate(tabsRect);
        if (rebuild && flowTabsScroll != null)
            LayoutRebuilder.MarkLayoutForRebuild(flowTabsScroll.transform as RectTransform);
    }

    string GetFlowTabKey(ProductionFlowPlan flow)
    {
        List<ItemDefinition> products = WorkerFlowAssigner.GetTerminalMenuProducts(flow);
        if (products.Count == 0) return "No output";
        var key = new System.Text.StringBuilder();
        foreach (ItemDefinition item in products)
            key.Append(item != null ? item.GetInstanceID() : 0).Append('|');
        return key.ToString();
    }

    string GetFlowTabLabel(ProductionFlowPlan flow, int flowIndex, out ItemDefinition previewItem)
    {
        List<ItemDefinition> products = WorkerFlowAssigner.GetTerminalMenuProducts(flow);
        previewItem = products.Count > 0 ? products[0] : null;
        if (previewItem == null) return "No output";

        string itemName = KitchenInventory.Instance != null
            ? KitchenInventory.Instance.GetDisplayName(previewItem)
            : (!string.IsNullOrWhiteSpace(previewItem.itemName) ? previewItem.itemName : previewItem.name);
        int matchingFlows = 0;
        int matchingIndex = 0;
        for (int i = 0; i < production.productionFlows.Count; i++)
        {
            List<ItemDefinition> otherProducts = WorkerFlowAssigner.GetTerminalMenuProducts(
                production.productionFlows[i]);
            if (otherProducts.Count == 0 || otherProducts[0] != previewItem) continue;
            matchingFlows++;
            if (i <= flowIndex) matchingIndex++;
        }

        string label = itemName;
        if (matchingFlows > 1) label += " #" + matchingIndex;
        if (products.Count > 1) label += " +" + (products.Count - 1);
        return label;
    }

    Button MakeFlowTab(Transform parent, string label, ItemDefinition previewItem, float width)
    {
        var go = new GameObject("FlowTab", typeof(RectTransform), typeof(Image),
            typeof(Button), typeof(LayoutElement), typeof(HorizontalLayoutGroup));
        go.transform.SetParent(parent, false);
        Image background = go.GetComponent<Image>();
        background.color = HudTabColors.Idle;
        LayoutElement size = go.GetComponent<LayoutElement>();
        size.minWidth = size.preferredWidth = width;
        size.flexibleWidth = 0f;
        size.minHeight = size.preferredHeight = 32f;
        HorizontalLayoutGroup layout = go.GetComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(5, 5, 2, 2);
        layout.spacing = 5f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        var previewObject = new GameObject("ItemPreview", typeof(RectTransform),
            typeof(RawImage), typeof(LayoutElement));
        previewObject.transform.SetParent(go.transform, false);
        LayoutElement previewSize = previewObject.GetComponent<LayoutElement>();
        previewSize.minWidth = previewSize.preferredWidth = 26f;
        previewSize.minHeight = previewSize.preferredHeight = 26f;
        RawImage preview = previewObject.GetComponent<RawImage>();
        Texture texture = previewItem != null
            ? ItemPreviewThumbnails.GetPrefab(previewItem.prefab, previewItem.itemName)
            : null;
        if (texture == null && previewItem != null && previewItem.previewIcon != null)
            texture = previewItem.previewIcon.texture;
        preview.texture = texture;
        preview.color = texture != null ? Color.white : Color.clear;
        preview.raycastTarget = false;

        var labelObject = new GameObject("Label", typeof(RectTransform),
            typeof(TextMeshProUGUI), typeof(LayoutElement));
        labelObject.transform.SetParent(go.transform, false);
        TextMeshProUGUI text = labelObject.GetComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;
        text.text = label;
        text.fontSize = 13f;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.color = Color.white;
        text.raycastTarget = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Truncate;
        text.enableAutoSizing = true;
        text.fontSizeMin = 10f;
        text.fontSizeMax = 13f;
        LayoutElement textSize = labelObject.GetComponent<LayoutElement>();
        textSize.minWidth = 0f;
        textSize.flexibleWidth = 1f;

        return go.GetComponent<Button>();
    }

    void RebuildStepRow()
    {
        if (stepRow == null) return;
        for (int i = stepRow.childCount - 1; i >= 0; i--)
            Destroy(stepRow.GetChild(i).gameObject);

        MakeRowPrefix(stepRow, "Stations");

        ProductionFlowPlan flow = production != null ? production.SelectedFlow : null;
        int count = flow != null && flow.stations.Count > 0 ? flow.stations.Count : flow != null ? flow.stepIds.Count : 0;
        if (count == 0)
        {
            MakeLabel(stepRow, "No stations", 12,
                new Color(0.7f, 0.74f, 0.8f, 1f), 24);
            return;
        }

        flow.EnsureLegacyConnections();
        if (flow.connections.Count > 0)
        {
            foreach (ProductionFlowConnection connection in flow.connections)
            {
                if (connection == null || connection.from == null || connection.to == null) continue;
                StationNode fromNode = StationNode.EnsureOn(connection.from);
                StationNode toNode = StationNode.EnsureOn(connection.to);
                string edgeLabel = (fromNode != null ? fromNode.DisplayName : connection.from.name)
                    + " → " + (toNode != null ? toNode.DisplayName : connection.to.name);
                Button edgeChip = MakeChip(stepRow, edgeLabel, Mathf.Clamp(48f + edgeLabel.Length * 6f, 110f, 210f));
                edgeChip.interactable = false;
            }
            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                var arrow = MakeLabel(stepRow, "→", 13, new Color(0.7f, 0.73f, 0.8f, 1f), 24);
                arrow.alignment = TextAlignmentOptions.Center;
                var arrowLayout = arrow.GetComponent<LayoutElement>();
                arrowLayout.minWidth = 14f;
                arrowLayout.preferredWidth = 14f;
                arrowLayout.flexibleWidth = 0f;
            }
            string label;
            if (flow.stations.Count > 0)
            {
                StationNode node = StationNode.EnsureOn(flow.stations[i]);
                label = node != null ? node.DisplayName : flow.stations[i].name;
            }
            else
            {
                FlowStationDef def = WorkerFlowAssigner.FindDef(flow.stepIds[i]);
                label = def != null ? def.label : flow.stepIds[i];
            }
            Button stationChip = MakeChip(stepRow, label, 86f);
            stationChip.interactable = false;
        }
    }

    void RefreshFlowSection()
    {
        try
        {
            EnsureFlowSection();
            if (production == null) return;

            production.EnsureProductionFlows();
            production.RefreshAutomaticProductionFlowNames();
            RefreshSystemEfficiency();
            ProductionFlowPlan flow = production.productionFlows[production.selectedFlowIndex];
            UpdateFlowHeader();
            if (flow != null
                && (ManagementModeController.Instance == null || !ManagementModeController.Instance.IsCapturingFlow))
            {
                WorkerFlowAssigner.SynchronizeFlowRoute(flow);
            }

            RebuildFlowListRow();
            RebuildStepRow();
            ConfigureWorkerAssignmentButtons();
            WorkerAssignmentLinkVisuals.SetFocusedFlow(flow);

            if (flowStatus == null)
            {
                LayoutFlowPanel();
                return;
            }

            if (flow.stations.Count == 0 && (flow.stepIds == null || flow.stepIds.Count == 0))
            {
                flowStatus.text = "Drag between stations to create a flow.";
                AppendShiftWorkerHint();
                LayoutFlowPanel();
                return;
            }

            var layout = WorkflowAnalysis.AnalyzeFlowLayout(flow);
            var sb = new System.Text.StringBuilder();
            sb.Append("<b>Output</b>  ").Append(FormatItemRate(layout.effectiveOutputPerMinute))
                .Append(" / ").Append(FormatItemRate(layout.stationCapacityPerMinute))
                .Append(" items/min  |  <b>Delivered</b> ")
                .Append(FormatItemRate(layout.actualOutputPerMinute)).Append("/min");
            if (!layout.usesScheduledForecast)
            {
                if (layout.transportShortfallPerMinute > 0.01f)
                {
                    int extraWorkers = WorkflowAnalysis.GetBaseWorkersNeeded(layout.transportShortfallPerMinute);
                    sb.Append("\n<color=#F2C66D>Coverage short by ")
                        .Append(FormatItemRate(layout.transportShortfallPerMinute)).Append("/min")
                        .Append(extraWorkers > 0 ? " · add " + extraWorkers + " worker(s)" : "")
                        .Append("</color>");
                }
            }
            flowStatus.text = sb.ToString();
            AppendShiftWorkerHint();
            LayoutFlowPanel();
        }
        finally
        {
            if (flowSectionNeedsTheme && flowPanel != null)
            {
                GameUITheme.ApplyTo(flowPanel);
                flowSectionNeedsTheme = false;
            }
        }
    }

    void AppendShiftWorkerHint()
    {
        if (flowStatus == null || GameTimeManager.Instance == null
            || !GameTimeManager.Instance.IsShiftInProgress)
            return;
        flowStatus.text += "\n<color=#77C7A5>Worker moves apply after delivery.</color>";
    }

    string GetRawResourceName(ItemDefinition resource)
    {
        if (resource == null) return "Unknown";

        CustomerOrderConfig config = production != null ? production.orderConfig : null;
        if (config != null)
        {
            if (config.IsBurger(resource)) return "Patty";
            if (resource == config.friesIngredient) return "Potatoes";
            if (config.IsFries(resource)) return "Potatoes";
            if (config.IsDrink(resource)) return "Shake";
        }

        return KitchenInventory.Instance != null
            ? KitchenInventory.Instance.GetDisplayName(resource)
            : (!string.IsNullOrEmpty(resource.itemName) ? resource.itemName : resource.name);
    }

    static void AppendDeliveryRateSummary(System.Text.StringBuilder text,
        ProductionFlowPlan selectedFlow, WorkflowAnalysis.FlowLayoutMetrics selectedMetrics)
    {
        if (text == null) return;

        if (selectedMetrics == null || selectedFlow == null
            || selectedFlow.stations == null || selectedFlow.stations.Count == 0)
        {
            text.Append("Add stations to see this flow capacity.");
            return;
        }

        if (selectedMetrics.usesScheduledForecast)
        {
            text.Append("<b>Workers:</b> ").Append(selectedMetrics.activeWorkerCount)
                .Append(" assigned | 4 items/trip")
                .Append("\n<b>Output:</b> ").Append(FormatItemRate(selectedMetrics.effectiveOutputPerMinute))
                .Append(" predicted / ").Append(FormatItemRate(selectedMetrics.stationCapacityPerMinute))
                .Append(" items/min target");
            float outputGap = selectedMetrics.stationCapacityPerMinute
                - selectedMetrics.effectiveOutputPerMinute;
            if (outputGap > 0.1f)
                text.Append(" (short ").Append(FormatItemRate(outputGap)).Append("/min)");
            text.Append("\n<b>Next minute:</b> ").Append(selectedMetrics.next60Output)
                .Append(" items at current stock");
            if (!string.IsNullOrEmpty(selectedMetrics.forecastWarning))
                text.Append("\n").Append(selectedMetrics.forecastWarning);
            return;
        }
        bool understaffed = selectedMetrics.transportShortfallPerMinute > 0.01f;
        text.Append("<b>Workers:</b> ")
            .Append(FormatItemRate(selectedMetrics.laborCapacityPerMinute)).Append(" / ")
            .Append(FormatItemRate(selectedMetrics.totalRateNeededPerMinute))
            .Append(" items/min load incl. station time and travel")
            .Append(" (").Append(selectedMetrics.activeWorkerCount).Append(" assigned");
        if (understaffed)
        {
            int extraWorkers = WorkflowAnalysis.GetBaseWorkersNeeded(selectedMetrics.transportShortfallPerMinute);
            text.Append("; short ").Append(FormatItemRate(selectedMetrics.transportShortfallPerMinute))
                .Append("; add ").Append(extraWorkers)
                .Append(extraWorkers == 1 ? " worker" : " workers")
                .Append(" at ")
                .Append(FormatItemRate(KitchenEmployee.BaseTransportItemsPerMinute))
                .Append("/min");
        }
        else
        {
            text.Append("; covered");
        }
        text.Append(")")
            .Append("\n<b>Output:</b> ")
            .Append(FormatItemRate(selectedMetrics.effectiveOutputPerMinute)).Append(" estimated / ")
            .Append(FormatItemRate(selectedMetrics.stationCapacityPerMinute)).Append(" items/min max");
        if (!string.IsNullOrEmpty(selectedMetrics.stationBottleneckName))
            text.Append(" (").Append(selectedMetrics.stationBottleneckName).Append(" limit)");
    }

    static string FormatItemRate(float rate)
    {
        return rate.ToString("0.0");
    }

    public void RefreshFlowOnly()
    {
        EnsureRefs();
        RefreshFlowSection();
    }

    public void AssignDraggedWorker(KitchenEmployee employee, ProductionFlowPlan flow, bool droppedOnFlowZone = false)
    {
        if (production == null || employee == null || flow == null) return;
        production.AddWorkerToFlow(flow, employee);
        if (droppedOnFlowZone)
            OnboardingTutorial.NotifyWorkerDroppedOnFlow();
        int flowIndex = production.productionFlows.IndexOf(flow);
        if (flowIndex >= 0)
            production.SelectProductionFlow(flowIndex);
        Sfx.Play(SfxId.UiClick);
        Refresh();
    }

    public void Refresh()
    {
        bool workerCardsRebuilt = false;
        try
        {
            EnsureRefs();
            ApplyCleanLayout();
            EnsureCardContainer();
            EnsureFlowSection();
            RefreshFlowSection();

            if (production == null)
            {
                if (countText != null) countText.text = string.Empty;
                if (costText != null) costText.text = "Hiring unavailable";
                if (hireButton != null) hireButton.interactable = false;
                SetHireButtonLabel("Hiring unavailable");
                return;
            }

            if (countText != null)
                countText.text = string.Empty;

            bool canHire = production.employeePrefab != null;
            if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress)
                canHire = false;
            var money = FindObjectOfType<MoneyManager>();
            int hireCostNow = production.GetHireCost();
            string hireLabel = hireCostNow <= 0 ? "Hire Worker · Free" : "Hire Worker · $" + hireCostNow;
            if (production.employeePrefab == null)
            {
                canHire = false;
                hireLabel = "Hiring unavailable";
            }
            else if (GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress)
            {
                canHire = false;
                hireLabel = "Available after shift";
            }
            else if (!production.CanHireWorker())
            {
                canHire = false;
                hireLabel = "Hiring unavailable";
            }
            else if (hireCostNow > 0 && money != null && !money.CanAfford(hireCostNow))
            {
                canHire = false;
                hireLabel = "Hire Worker · $" + hireCostNow;
            }

            if (costText != null)
                costText.text = string.Empty;

            if (hireButton != null)
            {
                hireButton.interactable = canHire;
                SetHireButtonLabel(hireLabel);
            }

            if (cardContainer == null) return;
            int employeeListSignature = GetEmployeeListSignature(production.employees);
            if (!hasDisplayedEmployeeList || employeeListSignature != displayedEmployeeListSignature)
            {
                Transform listHeader = cardContainer.Find("WorkerListHeader");
                for (int i = cardContainer.childCount - 1; i >= 0; i--)
                {
                    Transform child = cardContainer.GetChild(i);
                    if (child != listHeader) Destroy(child.gameObject);
                }

                int workerCount = production.employees != null ? production.employees.Count : 0;
                if (listHeader == null)
                    CreateWorkerListHeader(cardContainer, workerCount);
                else
                {
                    TextMeshProUGUI workerHeading = listHeader.Find("Title")?.GetComponent<TextMeshProUGUI>();
                    if (workerHeading != null) workerHeading.text = "Workers · " + workerCount;
                }
                if (production.employees != null)
                {
                    foreach (var emp in production.employees)
                    {
                        if (emp == null) continue;
                        var card = CreateCard();
                        if (card != null)
                        {
                            card.gameObject.name = "WorkerCard_" + emp.GetInstanceID();
                            card.Bind(emp);
                            card.transform.SetAsLastSibling();
                        }
                    }
                }

                displayedEmployeeListSignature = employeeListSignature;
                hasDisplayedEmployeeList = true;
                workerCardsRebuilt = true;
            }

            ConfigureWorkerAssignmentButtons();

            if (workerCardsRebuilt && cardContainer is RectTransform containerRect)
                LayoutRebuilder.ForceRebuildLayoutImmediate(containerRect);
        }
        finally
        {
            if (workerCardsRebuilt)
                GameUITheme.ApplyTo(transform);
        }
    }

    static int GetEmployeeListSignature(IList<KitchenEmployee> employees)
    {
        unchecked
        {
            int signature = 17;
            if (employees == null) return signature * 31;
            signature = signature * 31 + employees.Count;
            for (int i = 0; i < employees.Count; i++)
            {
                KitchenEmployee employee = employees[i];
                signature = signature * 31 + (employee != null ? employee.GetInstanceID() : 0);
                signature = signature * 31 + (employee != null && employee.employeeName != null
                    ? employee.employeeName.GetHashCode() : 0);
            }
            return signature;
        }
    }

    void CreateWorkerListHeader(Transform parent, int workerCount)
    {
        if (parent == null) return;
        var header = new GameObject("WorkerListHeader", typeof(RectTransform), typeof(LayoutElement),
            typeof(VerticalLayoutGroup));
        header.transform.SetParent(parent, false);
        var size = header.GetComponent<LayoutElement>();
        size.minHeight = 66f;
        size.preferredHeight = 66f;
        size.flexibleWidth = 1f;

        var layout = header.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(6, 6, 2, 2);
        layout.spacing = 2f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        TextMeshProUGUI title = MakeLabel(header.transform,
            "Workers  ·  " + workerCount, 18f,
            new Color(0.94f, 0.76f, 0.34f, 1f), 24f);
        title.gameObject.name = "Title";
        title.fontStyle = FontStyles.Bold;
        Transform hireRow = MakeRow(header.transform, "HireRow", 36f);
        HorizontalLayoutGroup hireRowLayout = hireRow.GetComponent<HorizontalLayoutGroup>();
        if (hireRowLayout != null) hireRowLayout.childAlignment = TextAnchor.MiddleRight;
        if (costText != null)
        {
            costText.transform.SetParent(hireRow, false);
            var costLayout = costText.GetComponent<LayoutElement>();
            if (costLayout == null) costLayout = costText.gameObject.AddComponent<LayoutElement>();
            costLayout.minWidth = 110f;
            costLayout.flexibleWidth = 1f;
            costText.alignment = TextAlignmentOptions.Left;
            costText.fontSize = 14f;
            costText.enableAutoSizing = true;
            costText.fontSizeMin = 12f;
            costText.fontSizeMax = 14f;
            costText.textWrappingMode = TextWrappingModes.NoWrap;
            costText.overflowMode = TextOverflowModes.Truncate;
            costText.gameObject.SetActive(false);
        }
        if (hireButton != null)
        {
            hireButton.transform.SetParent(hireRow, false);
            var hireLayout = hireButton.GetComponent<LayoutElement>();
            if (hireLayout == null) hireLayout = hireButton.gameObject.AddComponent<LayoutElement>();
            hireLayout.minWidth = 205f;
            hireLayout.preferredWidth = 210f;
            hireLayout.flexibleWidth = 0f;
            hireLayout.minHeight = 36f;
            hireLayout.preferredHeight = 36f;
            var hireLabel = hireButton.GetComponentInChildren<TextMeshProUGUI>(true);
            if (hireLabel != null)
            {
                hireLabel.text = "Hire Worker";
                hireLabel.fontSize = 15f;
                hireLabel.enableAutoSizing = true;
                hireLabel.fontSizeMin = 12f;
                hireLabel.fontSizeMax = 15f;
                hireLabel.textWrappingMode = TextWrappingModes.NoWrap;
            }
        }
    }

    void ConfigureWorkerAssignmentButtons()
    {
        if (production == null || cardContainer == null) return;
        ProductionFlowPlan selectedFlow = production.SelectedFlow;
        if (selectedFlow == null) return;
        for (int i = 0; i < cardContainer.childCount; i++)
        {
            WorkerCardUI card = cardContainer.GetChild(i).GetComponent<WorkerCardUI>();
            if (card == null || card.employee == null) continue;

            KitchenEmployee worker = card.employee;
            ProductionFlowPlan currentFlow = production.GetFlowForWorker(worker);
            bool assignedHere = currentFlow == selectedFlow;
            string label = assignedHere ? "Remove" : currentFlow == null
                ? "Assign" : "Move here";
            if (worker.HasPendingFlowReassignment)
            {
                ProductionFlowPlan pendingFlow = worker.PendingFlowReassignment;
                if (pendingFlow == selectedFlow)
                {
                    label = "Queued here";
                    assignedHere = true;
                }
                else if (pendingFlow == null && assignedHere)
                    label = "Queued off";
                else if (assignedHere)
                    label = "Queued move";
            }

            card.ConfigureFlowAssignment(label, assignedHere, () =>
            {
                if (assignedHere)
                {
                    production.RemoveWorkerFromFlow(selectedFlow, worker);
                    Sfx.Play(SfxId.UiClick);
                    Refresh();
                }
                else
                {
                    AssignDraggedWorker(worker, selectedFlow);
                }
            });
        }
    }

    WorkerCardUI CreateCard()
    {
        GameObject cardGo;
        if (workerCardPrefab != null)
            cardGo = Instantiate(workerCardPrefab, cardContainer);
        else
        {
            cardGo = WorkerCardPrefabBuilder.Build();
            cardGo.transform.SetParent(cardContainer, false);
        }

        var card = cardGo.GetComponent<WorkerCardUI>();
        if (card == null)
        {
            Debug.LogWarning("Worker card is missing WorkerCardUI.", cardGo);
            Destroy(cardGo);
            return null;
        }
        var dragSource = cardGo.GetComponent<WorkerFlowDragSource>();
        if (dragSource == null) dragSource = cardGo.AddComponent<WorkerFlowDragSource>();
        dragSource.Bind(card);

        // The worker name is a TMP_InputField, which handles its own drag
        // events for text selection and otherwise prevents the parent card's
        // drag handler from seeing a drag started there. Share the worker drag
        // source on that field too, so the obvious name area can drag to a flow.
        if (card.nameInputObject != null)
        {
            var nameDragSource = card.nameInputObject.GetComponent<WorkerFlowDragSource>();
            if (nameDragSource == null)
                nameDragSource = card.nameInputObject.AddComponent<WorkerFlowDragSource>();
            nameDragSource.Bind(card);
        }
        return card;
    }
}

class WorkerFlowDragSource : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    public static KitchenEmployee ActiveWorker { get; private set; }
    static WorkerFlowDragSource activeSource;

    WorkerCardUI card;
    CanvasGroup cardGroup;
    float originalAlpha;
    bool originalBlocksRaycasts;
    GameObject dragLabel;
    RectTransform dragLabelRect;
    Canvas rootCanvas;

    public void Bind(WorkerCardUI workerCard)
    {
        card = workerCard;
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        if (card == null) card = GetComponent<WorkerCardUI>();
        if (card == null || card.employee == null) return;

        FinishActiveDrag();
        activeSource = this;
        ActiveWorker = card.employee;
        cardGroup = GetComponent<CanvasGroup>();
        if (cardGroup == null) cardGroup = gameObject.AddComponent<CanvasGroup>();
        originalAlpha = cardGroup.alpha;
        originalBlocksRaycasts = cardGroup.blocksRaycasts;
        cardGroup.alpha = 0.55f;
        cardGroup.blocksRaycasts = false;

        CreateDragLabel(card.employee.employeeName);
        MoveDragLabel(eventData);
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (ActiveWorker == null) return;
        MoveDragLabel(eventData);
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        // Some nested worker-card controls handle their own drag events. Check
        // the release point once more so a drop on the flow target still lands.
        TryDropOnFlowUnderPointer(eventData);
        CleanupDrag();
    }

    static void TryDropOnFlowUnderPointer(PointerEventData eventData)
    {
        EventSystem eventSystem = EventSystem.current;
        if (eventSystem == null || ActiveWorker == null || eventData == null) return;

        var hits = new List<RaycastResult>();
        eventSystem.RaycastAll(eventData, hits);
        foreach (RaycastResult hit in hits)
        {
            WorkerFlowDropTarget target = hit.gameObject != null
                ? hit.gameObject.GetComponentInParent<WorkerFlowDropTarget>() : null;
            if (target != null && target.TryDropActiveWorker())
                return;
        }
    }

    void OnDisable()
    {
        if (activeSource == this)
            CleanupDrag();
    }

    void OnDestroy()
    {
        if (activeSource == this)
            CleanupDrag();
    }

    public static void FinishActiveDrag()
    {
        if (activeSource != null)
            activeSource.CleanupDrag();
        else
            ActiveWorker = null;
    }

    void CleanupDrag()
    {
        if (cardGroup != null)
        {
            cardGroup.alpha = originalAlpha;
            cardGroup.blocksRaycasts = originalBlocksRaycasts;
        }
        if (dragLabel != null) Destroy(dragLabel);
        dragLabel = null;
        dragLabelRect = null;
        rootCanvas = null;
        if (activeSource == this)
            activeSource = null;
        ActiveWorker = null;
    }

    void CreateDragLabel(string workerName)
    {
        rootCanvas = GetComponentInParent<Canvas>();
        if (rootCanvas == null) return;

        dragLabel = new GameObject("WorkerDragLabel", typeof(RectTransform), typeof(Image),
            typeof(CanvasGroup));
        dragLabel.transform.SetParent(rootCanvas.transform, false);
        dragLabel.transform.SetAsLastSibling();
        dragLabelRect = (RectTransform)dragLabel.transform;
        dragLabelRect.sizeDelta = new Vector2(190f, 34f);
        dragLabel.GetComponent<Image>().color = new Color(0.20f, 0.38f, 0.62f, 0.96f);
        var group = dragLabel.GetComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;

        var textObject = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
        textObject.transform.SetParent(dragLabel.transform, false);
        var textRect = (RectTransform)textObject.transform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(10f, 0f);
        textRect.offsetMax = new Vector2(-10f, 0f);
        var text = textObject.GetComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;
        text.text = workerName;
        text.fontSize = 13f;
        text.fontStyle = FontStyles.Bold;
        text.color = Color.white;
        text.alignment = TextAlignmentOptions.Center;
        text.raycastTarget = false;
    }

    void MoveDragLabel(PointerEventData eventData)
    {
        if (dragLabelRect == null || rootCanvas == null) return;
        RectTransform canvasRect = rootCanvas.transform as RectTransform;
        Camera camera = rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay
            ? null : rootCanvas.worldCamera;
        if (canvasRect != null && RectTransformUtility.ScreenPointToLocalPointInRectangle(
            canvasRect, eventData.position, camera, out Vector2 localPoint))
            dragLabelRect.localPosition = localPoint;
    }
}

class WorkerFlowDropTarget : MonoBehaviour, IDropHandler, IPointerEnterHandler, IPointerExitHandler
{
    WorkersUI owner;
    ProductionFlowPlan flow;
    Image image;
    Color normalColor;

    public void Bind(WorkersUI workersUi, ProductionFlowPlan targetFlow, Color color)
    {
        owner = workersUi;
        flow = targetFlow;
        image = GetComponent<Image>();
        normalColor = color;
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        if (WorkerFlowDragSource.ActiveWorker != null && image != null)
            image.color = new Color(0.24f, 0.62f, 0.48f, 1f);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        if (image != null) image.color = normalColor;
    }

    public void OnDrop(PointerEventData eventData)
    {
        TryDropActiveWorker();
    }

    public bool TryDropActiveWorker()
    {
        KitchenEmployee employee = WorkerFlowDragSource.ActiveWorker;
        if (employee == null || owner == null || flow == null) return false;
        WorkerFlowDragSource.FinishActiveDrag();
        owner.AssignDraggedWorker(employee, flow, droppedOnFlowZone: true);
        return true;
    }
}
