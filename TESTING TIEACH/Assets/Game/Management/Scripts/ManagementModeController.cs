using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Management mode: click a station in the world; a UI panel on the right
/// lets you assign workers and outputs.
/// </summary>
public class ManagementModeController : MonoBehaviour
{
    public static ManagementModeController Instance { get; private set; }

    static readonly List<UnityEngine.EventSystems.RaycastResult> FlowUiRaycastResults =
        new List<UnityEngine.EventSystems.RaycastResult>(16);
    static UnityEngine.EventSystems.PointerEventData flowUiPointerData;
    static UnityEngine.EventSystems.EventSystem flowUiEventSystem;

    public GameModeManager modeManager;
    public LayerMask clickLayer = -1;

    [Header("UI")]
    [Tooltip("Canvas that shows the station panel. Defaults to PlayerUI.")]
    public Canvas playerUICanvas;

    [Header("Station popup layout")]
    [Tooltip("Screen anchor for the popup (0=left/bottom, 1=right/top). Default pins to right-center.")]
    public Vector2 popupAnchor = new Vector2(1f, 0.5f);
    [Tooltip("Pivot on the popup panel itself. Match horizontal anchor for edge-aligned panels.")]
    public Vector2 popupPivot = new Vector2(1f, 0.5f);
    [Tooltip("Pixel offset from the anchor. Negative X pulls inward from the right edge.")]
    public Vector2 popupAnchoredPosition = new Vector2(-24f, 0f);

    [Header("Optional UI roots")]
    [Tooltip("Assign a scene copy of StationManagePopup to use your layout. If empty, looks for StationManagePopup under PlayerUI before creating one.")]
    public GameObject stationPopup;
    public TextMeshProUGUI stationTitleText;
    public TextMeshProUGUI workerInfoText;
    public TextMeshProUGUI outputInfoText;
    public TextMeshProUGUI statusText;
    public Button assignWorkerButton;
    public Button clearWorkerButton;
    public Button assignOutputButton;
    public Button clearOutputButton;
    public Transform workerListContainer;
    public TextMeshProUGUI productInfoText;
    public Transform productListContainer;
    public TextMeshProUGUI inventoryInfoText;
    int productBuildHash = int.MinValue;

    [Header("Station production previews")]
    public GameObject rawPattyPreviewPrefab;
    public GameObject cookedPattyPreviewPrefab;
    public GameObject rawFriesPreviewPrefab;
    public GameObject cookedFriesPreviewPrefab;
    public GameObject burgerPreviewPrefab;
    public GameObject drinkPreviewPrefab;
    public Texture2D timeToCompleteIcon;
    public Texture2D efficiencyIcon;

    GameObject productionDiagramRoot;
    GameObject productionInputCard;
    GameObject productionSecondInputCard;
    GameObject productionThirdInputCard;
    GameObject productionConversionRoot;
    GameObject productionOutputCard;
    Button productionOutputSelectButton;
    GameObject recipePickerRoot;
    Transform recipePickerContent;
    bool recipePickerOpen;
    RawImage productionInputPreview;
    RawImage productionSecondInputPreview;
    RawImage productionThirdInputPreview;
    RawImage productionOutputPreview;
    TextMeshProUGUI productionInputName;
    TextMeshProUGUI productionInputHeld;
    TextMeshProUGUI productionInputRate;
    TextMeshProUGUI productionSecondInputName;
    TextMeshProUGUI productionSecondInputHeld;
    TextMeshProUGUI productionSecondInputRate;
    TextMeshProUGUI productionThirdInputName;
    TextMeshProUGUI productionThirdInputHeld;
    TextMeshProUGUI productionThirdInputRate;
    TextMeshProUGUI productionOutputName;
    TextMeshProUGUI productionOutputHeld;
    TextMeshProUGUI productionOutputRate;
    TextMeshProUGUI productionCycleText;
    TextMeshProUGUI productionArrowText;
    GameObject productionRateControlRoot;
    TMP_InputField productionTargetRateInput;
    Slider productionRateSlider;
    TextMeshProUGUI productionRatePercentText;
    bool syncingProductionRateControls;
    GameObject stationSummaryRoot;
    TextMeshProUGUI stationStateExplanationText;
    readonly Button[] stationStateButtons = new Button[4];
    readonly TextMeshProUGUI[] stationStateButtonLabels = new TextMeshProUGUI[4];
    int expandedStationState = -1;
    GameObject pickupInventoryRoot;
    GameObject pickupSecondRow;
    Button pickupDiscardAllButton;
    TextMeshProUGUI pickupDiscardAllLabel;
    TextMeshProUGUI pickupStockText;
    readonly RawImage[] pickupSlotPreviews = new RawImage[8];
    readonly TextMeshProUGUI[] pickupSlotLabels = new TextMeshProUGUI[8];
    readonly TextMeshProUGUI[] pickupSlotExpiryLabels = new TextMeshProUGUI[8];

    [Header("Workflow decision support")]
    public GameObject workflowDecisionHud;
    public TextMeshProUGUI workflowDecisionText;

    [Header("Flow capture")]
    public GameObject flowCaptureHud;
    public TextMeshProUGUI flowCaptureTitle;
    public TextMeshProUGUI flowCapturePath;
    public Button flowCaptureFinishButton;
    public Button flowCaptureCancelButton;

    /// <summary>True when using a designer-placed popup (inspector or scene). Keeps your RectTransform.</summary>
    bool usingScenePopup;
    public bool HasOpenStationPanel => stationPopup != null && stationPopup.activeSelf;

    enum PendingAction { None, PickOutput, PickWorker }
    PendingAction pending;
    StationNode selectedStation;
    StationSelectionHighlight selectedHighlight;
    WorkerHoverHighlight hoveredWorkerHighlight;
    KitchenEmployee selectedEmployee;
    WorkerHoverHighlight selectedWorkerHighlight;

    StationNode outputDragSource;
    Vector2 outputDragStartScreen;
    bool outputDragActive;
    bool outputDragMoved;
    bool outputDragStartedOnRecipePreview;
    bool cachedShiftInProgress;
    LineRenderer outputDragPreview;
    const float OutputDragThresholdPixels = 14f;
    float nextWorkflowHudRefresh;
    const float StationDisplayRefreshInterval = 0.1f;
    float nextStationDisplayRefresh;
    float nextWorkerHoverRefresh;
    GameObject boundStationPopup;
    GameObject themedStationPopup;
    int themedPopupChildCount = -1;
    bool diagramModeValid;
    bool diagramOutputOnly;
    bool diagramTwoInputs;
    bool diagramThreeInputs;
    readonly Dictionary<RawImage, GameObject> diagramPreviewPrefabs = new Dictionary<RawImage, GameObject>();
    readonly Dictionary<RawImage, string> diagramPreviewLabels = new Dictionary<RawImage, string>();
    ProductionFlowPlan capturedFlow;
    readonly Dictionary<GameObject, GameObject> capturedOriginalOutputs = new Dictionary<GameObject, GameObject>();
    bool capturingNewFlow;
    readonly List<GameObject> editBackupStations = new List<GameObject>();
    readonly List<string> editBackupStepIds = new List<string>();
    readonly List<ProductionFlowConnection> editBackupConnections = new List<ProductionFlowConnection>();
    readonly Dictionary<GameObject, GameObject> editBackupOutputs = new Dictionary<GameObject, GameObject>();
    readonly List<StationSelectionHighlight> flowCaptureHighlights = new List<StationSelectionHighlight>();
    StationNode activeFlowNode;

    public bool IsCapturingFlow => capturedFlow != null;
    public ProductionFlowPlan CapturedFlow => capturedFlow;
    public KitchenEmployee SelectedEmployee => selectedEmployee;
    public GameObject SelectedStationObject => selectedStation != null ? selectedStation.gameObject : null;
    public GameObject TutorialSelectedStation => SelectedStationObject;
    public int TutorialStationSelectionRevision { get; private set; }
    bool IsShiftConfigurationLocked => GameTimeManager.Instance != null
        && GameTimeManager.Instance.IsShiftInProgress && !ShiftPlanningUI.IsPlanning;
    public bool TutorialRecipePickerOpen => recipePickerOpen
        && recipePickerRoot != null && recipePickerRoot.activeInHierarchy;
    public RectTransform TutorialRecipePickerPanel => TutorialRecipePickerOpen
        ? recipePickerRoot.transform.Find("Panel") as RectTransform : null;
    public Button TutorialOutputSelectButton => productionOutputSelectButton;

    public Button TutorialRecipeChoice(string choice)
    {
        if (!TutorialRecipePickerOpen || productListContainer == null || string.IsNullOrWhiteSpace(choice))
            return null;

        foreach (Button button in productListContainer.GetComponentsInChildren<Button>(false))
        {
            if (button == null || !button.gameObject.activeInHierarchy) continue;
            TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>(true);
            if (label != null && label.text.IndexOf(choice, System.StringComparison.OrdinalIgnoreCase) >= 0)
                return button;
        }
        return null;
    }

    void Awake()
    {
        Instance = this;
        if (modeManager == null) modeManager = FindObjectOfType<GameModeManager>();
        if (stationPopup != null)
            usingScenePopup = true;
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    void Start()
    {
        EnsurePopup();
        HidePopup();
        EnsureLinkVisuals();
        EnsureWorkflowDecisionHud();
        SetWorkflowDecisionHudVisible(false);
    }

    void EnsureLinkVisuals()
    {
        if (StationOutputLinkVisuals.Instance == null)
        {
            var go = new GameObject("StationOutputLinkVisuals");
            var visuals = go.AddComponent<StationOutputLinkVisuals>();
            visuals.modeManager = modeManager;
        }

        if (WorkerAssignmentLinkVisuals.Instance == null)
        {
            var go = new GameObject("WorkerAssignmentLinkVisuals");
            var visuals = go.AddComponent<WorkerAssignmentLinkVisuals>();
            visuals.modeManager = modeManager;
        }
    }

    public bool IsManageMode =>
        modeManager != null && modeManager.CurrentMode == GameModeManager.Mode.Manage;

    /// <summary>Select a worker from the Management UI and show their grid workflow.</summary>
    public void SelectWorker(KitchenEmployee employee)
    {
        if (!IsManageMode || employee == null) return;
        SelectEmployeeForAssignment(employee);
    }

    /// <summary>Select a flow from the Staff UI and focus its complete worker team.</summary>
    public void SelectFlow(ProductionFlowPlan flow)
    {
        if (!IsManageMode || flow == null) return;

        // Keep the management selection and the production-flow selection in
        // sync. The flow screen's runtime summary reads ProductionManager's
        // selected flow, so a management-only selection would otherwise leave
        // its efficiency bar showing a different flow.
        ProductionManager production = ProductionManager.Instance;
        if (production != null && production.productionFlows != null)
        {
            int flowIndex = production.productionFlows.IndexOf(flow);
            if (flowIndex >= 0)
                production.SelectProductionFlow(flowIndex);
        }

        if (selectedWorkerHighlight != null)
        {
            selectedWorkerHighlight.SetHovered(false);
            selectedWorkerHighlight = null;
        }
        selectedEmployee = null;
        SetWorkflowDecisionHudVisible(false);
        WorkerAssignmentLinkVisuals.SetFocusedFlow(flow);
    }

    void Update()
    {
        if (!IsManageMode)
        {
            CustomerWallDoor.HideActivePopup();
            if (IsCapturingFlow)
                CancelFlowCapture();
            if (selectedStation != null || pending != PendingAction.None || selectedEmployee != null
                || stationPopup != null && stationPopup.activeSelf)
                CancelAndHide();
            ClearWorkerHover();
            CancelOutputDrag();
            SetWorkflowDecisionHudVisible(false);
            return;
        }


        bool shiftInProgress = GameTimeManager.Instance != null && GameTimeManager.Instance.IsShiftInProgress;
        if (shiftInProgress != cachedShiftInProgress)
        {
            cachedShiftInProgress = shiftInProgress;
            if (shiftInProgress && recipePickerOpen) CloseRecipePicker();
            if (selectedStation != null) RefreshPopup();
        }

        // The pre-shift planning card is shown while the shift clock is active,
        // but players can still adjust stations and production flows then.
        if (shiftInProgress && !ShiftPlanningUI.IsPlanning)
        {
            if (outputDragActive && !IsCapturingFlow) CancelOutputDrag();
            if (selectedEmployee != null || selectedWorkerHighlight != null)
                ClearEmployeeSelection();
        }

        UpdateWorkerHover();
        UpdateOutputDragPreview();
        RefreshWorkflowDecisionHud();

        if (!UIInputFocusGuard.IsTyping && Input.GetKeyDown(KeyCode.Escape) && IsCapturingFlow)
        {
            CancelFlowCapture();
            PauseMenuUI.MarkEscapeHandled();
            return;
        }

        // Keep heat lamp inventory / recipe-station rates live while selected
        if (selectedStation != null
            && stationPopup != null
            && stationPopup.activeSelf
            && Time.unscaledTime >= nextStationDisplayRefresh)
        {
            nextStationDisplayRefresh = Time.unscaledTime + StationDisplayRefreshInterval;
            if (selectedStation.GetComponent<HeatLampStation>() != null)
                RefreshHeatLampInventory();
            else
                RefreshRecipeStationRatesLive();
            RefreshStationSummary();
        }

        if (!UIInputFocusGuard.IsTyping && Input.GetKeyDown(KeyCode.Escape) && HasCancellableManageAction())
        {
            if (PauseMenuUI.IsOpen)
                return;

            CancelOutputDrag();
            CancelAndHide();
            PauseMenuUI.MarkEscapeHandled();
            return;
        }

        // Flow capture owns world-pointer input while its route editor is open.
        // The Kitchen workspace state stays open during capture, so this guard
        // must not let a stale placement/drag state swallow flow mouse events.
        if (!IsCapturingFlow && MainHudTabs.IsKitchenWorkspaceOpen)
        {
            BuildPlacer placer = FindFirstObjectByType<BuildPlacer>(FindObjectsInactive.Include);
            if (placer != null && (placer.IsPlacing || placer.IsDragging))
            {
                CancelOutputDrag();
                return;
            }
        }

        if (Input.GetMouseButtonUp(0))
        {
            HandleMouseUp();
            return;
        }

        if (!Input.GetMouseButtonDown(0)) return;
        if (Camera.main == null) return;
        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
        bool directFlowEditing = MainHudTabs.IsKitchenWorkspaceOpen && !IsShiftConfigurationLocked;
        // Station previews are clickable world-space UI. They can overlap both
        // the station mesh and the flow route, so resolve the station first and
        // let a drag begin there instead of allowing the route hit target or its
        // preview button to consume the press.
        StationNode directFlowStation = directFlowEditing
            ? FindSelectableStationUnderRay(ray) : null;
        if (IsPointerOverUI(directFlowStation)) return;

        if (!IsCapturingFlow && directFlowEditing && directFlowStation == null
            && WorkerAssignmentLinkVisuals.Instance != null
            && WorkerAssignmentLinkVisuals.Instance.TryGetFlowConnectionAtScreenPoint(
                Input.mousePosition, 14f, out _,
                out GameObject clickedFrom, out GameObject clickedTo))
        {
            ProductionManager production = ProductionManager.Instance;
            if (production != null && production.RemoveFlowConnection(clickedFrom, clickedTo,
                out ProductionFlowPlan updatedFlow))
            {
                production.SelectProductionFlow(production.productionFlows.IndexOf(updatedFlow));
                WorkerAssignmentLinkVisuals.SetFocusedFlow(updatedFlow);
                WorkerAssignmentLinkVisuals.NotifyLinksChanged();
                RefreshWorkersUi();
                Sfx.Play(SfxId.ClearOutput);
                SetStatus("Removed connection: " + StationNode.EnsureOn(clickedFrom).DisplayName
                    + " to " + StationNode.EnsureOn(clickedTo).DisplayName + "."
                    + " Drag between stations to reconnect them.");
                return;
            }
        }

        if (IsCapturingFlow)
        {
            CustomerWallDoor.HideActivePopup();
            StationNode flowStation = FindFlowCaptureStartStation(ray);
            if (flowStation != null)
                BeginOutputDrag(flowStation);
            return;
        }
        bool hasPhysicsHit = Physics.Raycast(ray, out RaycastHit hit, 500f, clickLayer);
        if (!hasPhysicsHit)
        {
            hit = default;
        }

        // Click worker first: select them for station assignment.
        var clickedEmployee = hasPhysicsHit ? hit.collider.GetComponentInParent<KitchenEmployee>() : null;
        if (clickedEmployee != null && !IsCapturingFlow)
        {
            if (IsShiftConfigurationLocked)
                return;
            CustomerWallDoor.HideActivePopup();
            CancelOutputDrag();
            SelectEmployeeForAssignment(clickedEmployee);
            return;
        }

        CustomerWallDoor clickedDoor = hasPhysicsHit ? hit.collider.GetComponentInParent<CustomerWallDoor>() : null;
        if (clickedDoor != null && !IsCapturingFlow)
        {
            CancelOutputDrag();
            ClearEmployeeSelection();
            ClearSelection();
            clickedDoor.ShowRolePopup();
            return;
        }

        CustomerWallDoor.HideActivePopup();

        StationNode node = directFlowStation ?? FindSelectableStationUnderRay(ray);
        if (node == null)
        {
            if (pending == PendingAction.None && !IsCapturingFlow)
            {
                ClearEmployeeSelection();
                ClearSelection();
            }
            CancelOutputDrag();
            return;
        }

        // Station output assignment is intentionally disabled. Routing belongs to flows.
        if (pending == PendingAction.PickOutput)
        {
            pending = PendingAction.None;
            SetStatus("Station outputs are controlled by the assigned flow.");
            return;
        }

        // Worker selected → assign to clicked station.
        if (selectedEmployee != null)
        {
            CancelOutputDrag();
            TryAssignEmployeeToStation(selectedEmployee, node);
            return;
        }

        if (directFlowEditing)
        {
            HidePopup();
            BeginOutputDrag(node);
            return;
        }

        // Start potential drag-to-assign-output from this station.
        SelectStation(node);
    }

    void HandleMouseUp()
    {
        if (!outputDragActive)
            return;

        StationNode source = outputDragSource;
        bool startedOnRecipePreview = outputDragStartedOnRecipePreview;
        bool wasDrag = outputDragMoved
            || (Vector2.Distance(outputDragStartScreen, Input.mousePosition) >= OutputDragThresholdPixels);

        StationNode target = null;
        if (wasDrag && Camera.main != null)
        {
            Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
            if (IsCapturingFlow || MainHudTabs.IsKitchenWorkspaceOpen)
            {
                target = FindFlowCaptureDropStation(ray);
                if (IsPointerOverUI(target))
                    target = null;
            }
            else if (!IsPointerOverUI()
                && Physics.Raycast(ray, out RaycastHit hit, 500f, clickLayer))
                target = StationNode.FindFromCollider(hit.collider);
        }

        CancelOutputDrag();

        if (IsCapturingFlow)
        {
            if (!wasDrag)
            {
                AddCapturedFlowStation(source);
                return;
            }
            if (source == null || target == null)
            {
                SetStatus("Flow connection cancelled. Release over another station.");
                return;
            }
            TryConnectCapturedFlowStations(source, target);
            return;
        }

        if (MainHudTabs.IsKitchenWorkspaceOpen && !IsShiftConfigurationLocked)
        {
            if (!wasDrag)
            {
                if (source != null && !startedOnRecipePreview) SelectStation(source);
                return;
            }
            if (source == null || target == null)
            {
                SetStatus("Connection cancelled. Release over another station.");
                return;
            }
            if (!CanLinkOutput(source, target, out string reason, checkLegacyCycle: false))
            {
                SetStatus(reason);
                return;
            }
            ProductionManager production = ProductionManager.Instance;
            if (production == null || !production.TryConnectStationsIntoFlow(
                source.gameObject, target.gameObject, out ProductionFlowPlan updatedFlow,
                out reason))
            {
                SetStatus(reason);
                return;
            }
            production.SelectProductionFlow(production.productionFlows.IndexOf(updatedFlow));
            WorkerAssignmentLinkVisuals.SetFocusedFlow(updatedFlow);
            WorkerAssignmentLinkVisuals.NotifyLinksChanged();
            RefreshWorkersUi();
            Sfx.Play(SfxId.AssignOutput);
            SetStatus("Connected " + source.DisplayName + " to " + target.DisplayName
                + ". Click a flow line to remove it.");
            return;
        }

        if (!wasDrag || source == null)
            return;

        if (target == null)
        {
            SetStatus("Output link cancelled. Release over another station.");
            return;
        }

        ApplyOutputLink(source, target);
    }

    void BeginOutputDrag(StationNode source)
    {
        if (!IsCapturingFlow && IsShiftConfigurationLocked) return;
        bool directFlowEditing = !IsCapturingFlow && MainHudTabs.IsKitchenWorkspaceOpen;
        if (!IsCapturingFlow && !directFlowEditing && source != null && !CanHaveOutput(source))
        {
            CancelOutputDrag();
            SetStatus(source.DisplayName + " is an endpoint and cannot send output onward.");
            return;
        }

        outputDragSource = source;
        outputDragStartScreen = Input.mousePosition;
        outputDragActive = source != null;
        outputDragMoved = false;
        outputDragStartedOnRecipePreview = IsPointerOverStationPreview(source);
        EnsureOutputDragPreview();
        SetStatus(IsCapturingFlow || directFlowEditing
            ? "Drag from " + source.DisplayName + " to connect it to another station."
            : "Drag from this station to a compatible station, then release to set its output.");
    }

    void CancelOutputDrag()
    {
        outputDragActive = false;
        outputDragMoved = false;
        outputDragSource = null;
        outputDragStartedOnRecipePreview = false;
        if (outputDragPreview != null)
            outputDragPreview.enabled = false;
    }

    void UpdateOutputDragPreview()
    {
        if (!outputDragActive || outputDragSource == null || Camera.main == null)
        {
            if (outputDragPreview != null)
                outputDragPreview.enabled = false;
            return;
        }

        float moved = Vector2.Distance(outputDragStartScreen, Input.mousePosition);
        if (moved >= OutputDragThresholdPixels)
            outputDragMoved = true;

        if (!outputDragMoved)
        {
            if (outputDragPreview != null)
                outputDragPreview.enabled = false;
            return;
        }

        EnsureOutputDragPreview();
        Vector3 from = GetStationAnchor(outputDragSource.gameObject);
        Vector3 to = from;
        bool flowLinkInteraction = IsCapturingFlow
            || (MainHudTabs.IsKitchenWorkspaceOpen && !IsShiftConfigurationLocked);

        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
        StationNode hoveredTarget = null;
        if (flowLinkInteraction)
        {
            hoveredTarget = FindFlowCaptureDropStation(ray);
            if (hoveredTarget != null)
                to = KitchenEmployee.GetInteractionPosition(hoveredTarget.gameObject);
            else
            {
                GridManager grid = GridManager.Instance;
                float floorY = grid != null ? grid.Origin.y : from.y;
                var floorPlane = new Plane(Vector3.up, new Vector3(0f, floorY, 0f));
                if (floorPlane.Raycast(ray, out float enter))
                    to = ray.GetPoint(enter);
            }
        }
        else if (Physics.Raycast(ray, out RaycastHit hit, 500f, clickLayer))
        {
            hoveredTarget = StationNode.FindFromCollider(hit.collider);
            to = hoveredTarget != null ? GetStationAnchor(hoveredTarget.gameObject) : hit.point;
        }
        else if (Physics.Raycast(ray, out hit, 500f))
        {
            to = hit.point;
        }
        else
        {
            // Project onto a horizontal plane near the source.
            var plane = new Plane(Vector3.up, from);
            if (plane.Raycast(ray, out float enter))
                to = ray.GetPoint(enter);
        }

        outputDragPreview.enabled = true;
        if (flowLinkInteraction)
        {
            GridManager grid = GridManager.Instance;
            if (grid != null)
            {
                Vector3 flowNode = grid.GetCellCenter(
                    KitchenEmployee.GetInteractionPosition(outputDragSource.gameObject));
                from = WorkerAssignmentLinkVisuals.GetNearestPlacedTileCenter(
                    outputDragSource.gameObject, grid, flowNode);
                // Keep the in-progress connection easy to see above station
                // previews and floor markings. The committed flow route still
                // snaps to the tile grid after the player releases the drag.
                float y = grid.Origin.y + 1.25f;
                from.y = y;
                if (hoveredTarget != null)
                {
                    to = GetStationVisualCenter(hoveredTarget.transform);
                    float bridgeY = Mathf.Max(y, GetStationBounds(hoveredTarget.transform).max.y) + 0.55f;
                    outputDragPreview.positionCount = 4;
                    outputDragPreview.SetPosition(0, from);
                    outputDragPreview.SetPosition(1, new Vector3(from.x, bridgeY, from.z));
                    outputDragPreview.SetPosition(2, new Vector3(to.x, bridgeY, to.z));
                    outputDragPreview.SetPosition(3, to);
                }
                else
                {
                    to = grid.GetCellCenter(to);
                    to.y = y;
                    outputDragPreview.positionCount = 2;
                    outputDragPreview.SetPosition(0, from);
                    outputDragPreview.SetPosition(1, to);
                }
            }
        }
        else
        {
            if (hoveredTarget != null)
                to = GetStationVisualCenter(hoveredTarget.transform);
            float bridgeY = hoveredTarget != null
                ? Mathf.Max(from.y, GetStationBounds(hoveredTarget.transform).max.y) + 0.55f
                : Mathf.Max(from.y, to.y) + 1.5f;
            outputDragPreview.positionCount = 4;
            outputDragPreview.SetPosition(0, from);
            outputDragPreview.SetPosition(1, new Vector3(from.x, bridgeY, from.z));
            outputDragPreview.SetPosition(2, new Vector3(to.x, bridgeY, to.z));
            outputDragPreview.SetPosition(3, to);
        }

        Color previewColor = new Color(1f, 0.7f, 0.2f, 0.9f);
        if (hoveredTarget != null)
            previewColor = (IsCapturingFlow
                ? CanConnectCapturedFlowStations(outputDragSource, hoveredTarget, out _)
                : CanLinkOutput(outputDragSource, hoveredTarget, out _,
                    checkLegacyCycle: !flowLinkInteraction))
                ? new Color(0.35f, 0.9f, 0.58f, 0.95f)
                : new Color(0.95f, 0.28f, 0.25f, 0.95f);
        outputDragPreview.startColor = previewColor;
        outputDragPreview.endColor = previewColor;
        if (outputDragPreview.material != null)
            outputDragPreview.material.color = previewColor;
    }

    static Bounds GetStationBounds(Transform station)
    {
        if (station == null) return new Bounds();
        Collider collider = station.GetComponentInChildren<Collider>();
        if (collider != null && collider.enabled && !collider.isTrigger)
            return collider.bounds;
        Renderer renderer = station.GetComponentInChildren<Renderer>();
        return renderer != null ? renderer.bounds : new Bounds(station.position, Vector3.one);
    }

    static Vector3 GetStationVisualCenter(Transform station)
    {
        return GetStationBounds(station).center;
    }

    void EnsureOutputDragPreview()
    {
        if (outputDragPreview != null) return;

        var go = new GameObject("OutputDragPreview");
        go.transform.SetParent(transform, false);
        outputDragPreview = go.AddComponent<LineRenderer>();
        outputDragPreview.useWorldSpace = true;
        outputDragPreview.positionCount = 4;
        outputDragPreview.startWidth = 0.08f;
        outputDragPreview.endWidth = 0.05f;
        outputDragPreview.numCapVertices = 4;
        outputDragPreview.numCornerVertices = 4;
        outputDragPreview.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        outputDragPreview.receiveShadows = false;

        var shader = Shader.Find("Sprites/Default")
                     ?? Shader.Find("Universal Render Pipeline/Unlit")
                     ?? Shader.Find("Unlit/Color");
        var mat = new Material(shader);
        var color = new Color(1f, 0.7f, 0.2f, 0.9f);
        mat.color = color;
        outputDragPreview.material = mat;
        outputDragPreview.startColor = color;
        outputDragPreview.endColor = color;
        outputDragPreview.enabled = false;
    }

    static Vector3 GetStationAnchor(GameObject go)
    {
        if (go == null) return Vector3.zero;
        var renderers = go.GetComponentsInChildren<Renderer>();
        if (renderers != null && renderers.Length > 0)
        {
            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
            {
                if (renderers[i] == null || renderers[i] is LineRenderer) continue;
                if (renderers[i].GetComponentInParent<Canvas>() != null) continue;
                b.Encapsulate(renderers[i].bounds);
            }
            return new Vector3(b.center.x, b.max.y + 0.15f, b.center.z);
        }

        var col = go.GetComponentInChildren<Collider>();
        if (col != null)
        {
            var b = col.bounds;
            return new Vector3(b.center.x, b.max.y + 0.15f, b.center.z);
        }

        return go.transform.position + Vector3.up;
    }

    void ApplyOutputLink(StationNode from, StationNode to)
    {
        if (IsShiftConfigurationLocked) return;
        if (!CanLinkOutput(from, to, out string reason))
        {
            SetStatus(reason);
            return;
        }

        from.SetOutput(to.gameObject);
        Sfx.Play(SfxId.AssignOutput);
        if (selectedStation == from)
            RefreshPopup();
        StationOutputLinkVisuals.NotifyLinksChanged();
        SetStatus($"Output set: {from.DisplayName} → {to.DisplayName}");
    }

    bool CanLinkOutput(StationNode from, StationNode to, out string reason, bool checkLegacyCycle = true)
    {
        reason = "That output link is not valid.";
        if (from == null || to == null)
        {
            reason = "Release over another station to set the output.";
            return false;
        }
        if (from == to)
        {
            reason = "A station cannot send output to itself.";
            return false;
        }
        if (!CanHaveOutput(from))
        {
            reason = from.DisplayName + " is an endpoint and cannot have an output link.";
            return false;
        }
        if (checkLegacyCycle && WouldCreateOutputCycle(from, to))
        {
            reason = "That link would create a production loop.";
            return false;
        }

        CustomerOrderConfig config = ProductionManager.Instance != null
            ? ProductionManager.Instance.orderConfig : null;
        if (config == null)
        {
            reason = "Production recipes are not available.";
            return false;
        }

        GrillStation sourceGrill = from.GetComponent<GrillStation>();
        AssemblyStation sourceAssembly = from.GetComponent<AssemblyStation>();
        FreezerStation sourceFreezer = from.GetComponent<FreezerStation>();
        PantryStation sourcePantry = from.GetComponent<PantryStation>();
        if (sourceGrill != null && !sourceGrill.HasProductSelected)
        {
            reason = "Choose the Grill recipe before assigning its output.";
            return false;
        }
        if (sourceAssembly != null && sourceAssembly.GetSelectedRecipe() == null)
        {
            reason = "Choose the Assembly recipe before assigning its output.";
            return false;
        }
        if (sourceFreezer != null && !sourceFreezer.HasItemSelected)
        {
            reason = "Choose the Freezer ingredient before assigning its output.";
            return false;
        }
        if (sourcePantry != null && !sourcePantry.HasItemSelected)
        {
            reason = "Choose the Pantry ingredient before assigning its output.";
            return false;
        }

        GrillStation targetGrill = to.GetComponent<GrillStation>();
        AssemblyStation targetAssembly = to.GetComponent<AssemblyStation>();
        if (targetGrill != null && !targetGrill.HasProductSelected)
        {
            reason = "Choose the destination Grill recipe first.";
            return false;
        }
        if (targetAssembly != null && targetAssembly.GetSelectedRecipe() == null)
        {
            reason = "Choose the destination Assembly recipe first.";
            return false;
        }

        if (sourcePantry != null)
            return CanPantryFeed(sourcePantry, to, config, out reason);

        ItemDefinition produced = GetStationOutputItem(from, config);
        if (produced == null)
        {
            reason = from.DisplayName + " has no recipe output to route.";
            return false;
        }

        if (!CanStationAccept(to, produced, config))
        {
            reason = to.DisplayName + " cannot accept " + DisplayItemName(produced) + ".";
            return false;
        }

        reason = null;
        return true;
    }

    static bool CanHaveOutput(StationNode node)
    {
        return node != null
            && node.GetComponent<HeatLampStation>() == null
            && node.GetComponent<Register>() == null;
    }

    static bool WouldCreateOutputCycle(StationNode source, StationNode target)
    {
        var visited = new HashSet<StationNode>();
        StationNode current = target;
        while (current != null && visited.Add(current))
        {
            if (current == source) return true;
            GameObject next = current.outputTarget;
            current = next != null ? next.GetComponent<StationNode>() : null;
        }
        return false;
    }

    static ItemDefinition GetStationOutputItem(StationNode station, CustomerOrderConfig config)
    {
        if (station == null || config == null) return null;
        FreezerStation freezer = station.GetComponent<FreezerStation>();
        if (freezer != null) return freezer.selectedItem;
        PantryStation pantry = station.GetComponent<PantryStation>();
        if (pantry != null) return pantry.selectedItem;
        GrillStation grill = station.GetComponent<GrillStation>();
        if (grill != null) return grill.GetSelectedOutput();
        CuttingStation cutting = station.GetComponent<CuttingStation>();
        if (cutting != null) return cutting.GetSelectedRecipe()?.output;
        FryerStation fryer = station.GetComponent<FryerStation>();
        if (fryer != null) return fryer.GetSelectedOutput();
        if (station.GetComponent<DrinkStation>() != null) return config.drinkItem;
        AssemblyStation assembly = station.GetComponent<AssemblyStation>();
        return assembly != null ? assembly.GetSelectedRecipe()?.output : null;
    }

    static bool CanPantryFeed(PantryStation pantry, StationNode target,
        CustomerOrderConfig config, out string reason)
    {
        reason = null;
        if (pantry != null && CanPantryIngredientFeed(pantry.selectedItem, target, config)) return true;
        reason = pantry != null && pantry.HasItemSelected
            ? "This Pantry's ingredient does not match the station's selected recipe."
            : "Choose what this Pantry stores first.";
        return false;
    }

    static bool CanPantryIngredientFeed(ItemDefinition stored, StationNode target, CustomerOrderConfig config)
    {
        if (stored == null)
        {
            return false;
        }
        if (target.GetComponent<CuttingStation>() != null)
        {
            CuttingStation cutting = target.GetComponent<CuttingStation>();
            if (cutting != null && cutting.CanProcess(stored)) return true;
            return false;
        }
        if (target.GetComponent<FryerStation>() != null)
        {
            FryerStation fryer = target.GetComponent<FryerStation>();
            StationProcessingRecipeDefinition fryerRecipe = fryer != null
                ? config.GetFryerRecipe(fryer.GetSelectedOutput()) : null;
            ItemDefinition required = fryerRecipe != null ? fryerRecipe.input : config.slicedPotatoIngredient;
            if (stored == required) return true;
            return false;
        }

        AssemblyStation assembly = target.GetComponent<AssemblyStation>();
        AssemblyRecipeDefinition recipe = assembly != null ? assembly.GetSelectedRecipe() : null;
        if (recipe != null && ((recipe.pantryInput == stored && recipe.rawPantryInput == null)
            || (recipe.processedInputFromPantry && recipe.processedInput == stored)
            || (recipe.thirdInput == stored && recipe.rawThirdInput == null
                && (recipe.thirdSupplyPipeline == null || recipe.thirdSupplyPipeline.Length == 0))))
            return true;

        return false;
    }

    static bool CanStationAccept(StationNode target, ItemDefinition item, CustomerOrderConfig config)
    {
        if (target == null || item == null || config == null) return false;
        if (target.GetComponent<GrillStation>() != null)
        {
            GrillStation grill = target.GetComponent<GrillStation>();
            // A Grill recipe can accept more than its main patty input. For
            // example, Burger with Cheese has a sliced-cheese branch from Cutting.
            return grill != null && grill.CanAcceptInput(item, 1);
        }
        CuttingStation cutting = target.GetComponent<CuttingStation>();
        if (cutting != null)
            return cutting.CanProcess(item);
        if (target.GetComponent<FryerStation>() != null)
        {
            FryerStation fryer = target.GetComponent<FryerStation>();
            StationProcessingRecipeDefinition fryerRecipe = fryer != null
                ? config.GetFryerRecipe(fryer.GetSelectedOutput()) : null;
            return fryerRecipe != null ? item == fryerRecipe.input : item == config.slicedPotatoIngredient;
        }

        AssemblyStation assembly = target.GetComponent<AssemblyStation>();
        if (assembly != null)
        {
            AssemblyRecipeDefinition recipe = assembly.GetSelectedRecipe();
            if (recipe == null) return false;
            ItemDefinition processedInput = recipe.processedInput != null
                ? recipe.processedInput : config.cookedPattyIngredient;
            return item == processedInput || item == recipe.pantryInput
                || (assembly.IsMk2 && item == recipe.thirdInput);
        }

        if (target.GetComponent<HeatLampStation>() != null)
            return config.IsBurger(item) || config.IsFries(item) || config.IsDrink(item);

        return false;
    }

    void RevalidateSelectedStationOutput()
    {
        if (selectedStation == null || selectedStation.outputTarget == null) return;
        StationNode target = selectedStation.outputTarget.GetComponent<StationNode>();
        if (CanLinkOutput(selectedStation, target, out _)) return;
        selectedStation.ClearOutput();
        StationOutputLinkVisuals.NotifyLinksChanged();
    }

    void SelectEmployeeForAssignment(KitchenEmployee emp)
    {
        if (emp == null) return;

        // Cancel output picking if we switch to worker assignment.
        if (pending == PendingAction.PickOutput)
            pending = PendingAction.None;

        SetSelectedEmployee(emp);
        ClearSelection();
        SetStatus(emp.employeeName + " selected — click any station to assign them.");
    }

    void SetSelectedEmployee(KitchenEmployee emp)
    {
        if (selectedEmployee == emp) return;

        if (selectedWorkerHighlight != null)
        {
            selectedWorkerHighlight.SetHovered(false);
            selectedWorkerHighlight = null;
        }

        selectedEmployee = emp;
        if (selectedEmployee != null)
        {
            selectedWorkerHighlight = WorkerHoverHighlight.EnsureOn(selectedEmployee);
            if (selectedWorkerHighlight != null)
                selectedWorkerHighlight.SetHovered(true);
        }

        FocusEmployeeFlow(selectedEmployee);
        RefreshWorkflowDecisionHud();
    }

    void FocusEmployeeFlow(KitchenEmployee employee)
    {
        ProductionManager production = ProductionManager.Instance != null
            ? ProductionManager.Instance
            : FindObjectOfType<ProductionManager>();
        ProductionFlowPlan flow = production != null ? production.GetFlowForWorker(employee) : null;
        if (production != null && flow != null)
        {
            int index = production.productionFlows.IndexOf(flow);
            if (index >= 0)
                production.SelectProductionFlow(index);
            WorkerAssignmentLinkVisuals.SetFocusedFlow(flow);
        }
        else
        {
            WorkerAssignmentLinkVisuals.SetFocusedWorker(employee);
        }

        WorkersUI workersUi = FindObjectOfType<WorkersUI>();
        if (workersUi != null && workersUi.isActiveAndEnabled)
            workersUi.Refresh();
    }

    void ClearEmployeeSelection()
    {
        if (selectedWorkerHighlight != null)
        {
            // Keep hover glow if the cursor is still over this worker.
            bool keepHover = hoveredWorkerHighlight == selectedWorkerHighlight;
            if (!keepHover)
                selectedWorkerHighlight.SetHovered(false);
            selectedWorkerHighlight = null;
        }
        selectedEmployee = null;
        SetWorkflowDecisionHudVisible(false);
        // If a station is still selected, show its worker link instead of clearing.
        if (selectedStation != null)
            WorkerAssignmentLinkVisuals.SetFocusedStation(selectedStation);
        else
            WorkerAssignmentLinkVisuals.ClearFocus();
    }

    void TryAssignEmployeeToStation(KitchenEmployee emp, StationNode node)
    {
        if (IsShiftConfigurationLocked) return;
        if (emp == null || node == null) return;

        if (!node.IsWorkStation)
        {
            SetStatus("Only kitchen/register stations can have workers.");
            return;
        }

        if (emp.IsAssignedTo(node.gameObject))
        {
            SetStatus(emp.employeeName + " is already assigned to " + node.DisplayName + ".");
            SelectStation(node);
            return;
        }

        node.SetWorker(emp);
        Sfx.Play(SfxId.AssignWorker);
        TutorialVoiceEvents.Raise(TutorialVoiceEventId.WorkerAssigned);
        WorkerAssignmentLinkVisuals.NotifyLinksChanged();

        SetStatus(emp.employeeName + " assigned to " + node.DisplayName +
                  ". Click another station or Esc.");
        SelectStation(node);
        // Keep employee selected so you can assign them to more stations.
        SetSelectedEmployee(emp);
    }

    void UpdateWorkerHover()
    {
        // Hover follows a moving camera without repeating the same world query
        // at the rendering rate. Click selection is still resolved immediately.
        if (Time.unscaledTime < nextWorkerHoverRefresh) return;
        nextWorkerHoverRefresh = Time.unscaledTime + 1f / 30f;
        if (Camera.main == null || IsPointerOverUI())
        {
            ClearWorkerHover();
            return;
        }

        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
        if (!Physics.Raycast(ray, out RaycastHit hit, 500f, clickLayer))
        {
            ClearWorkerHover();
            return;
        }

        var employee = hit.collider.GetComponentInParent<KitchenEmployee>();
        if (employee == null)
        {
            ClearWorkerHover();
            return;
        }

        var highlight = WorkerHoverHighlight.EnsureOn(employee);
        if (hoveredWorkerHighlight == highlight) return;

        ClearWorkerHover();
        hoveredWorkerHighlight = highlight;
        if (hoveredWorkerHighlight != null)
            hoveredWorkerHighlight.SetHovered(true);
    }

    void ClearWorkerHover()
    {
        if (hoveredWorkerHighlight == null) return;
        // Don't clear glow if this worker is the selected assignment source.
        if (hoveredWorkerHighlight == selectedWorkerHighlight)
        {
            hoveredWorkerHighlight = null;
            return;
        }
        hoveredWorkerHighlight.SetHovered(false);
        hoveredWorkerHighlight = null;
    }

    void SelectStation(StationNode node)
    {
        CloseRecipePicker();
        Sfx.Play(SfxId.StationSelect);
        SetSelectedStation(node);
        if (MainHudTabs.IsKitchenWorkspaceOpen)
            FindFirstObjectByType<BuildPlacer>(FindObjectsInactive.Include)
                ?.SelectStationForUnifiedWorkspace(node.gameObject);
        pending = PendingAction.None;
        EnsurePopup();
        if (stationPopup != null)
            stationPopup.SetActive(true);
        ShiftPlanningUI.SetStationPopupOpen(true);
        RefreshPopup();
        WorkerAssignmentLinkVisuals.SetFocusedStation(node);

        var t = node != null ? node.StationType : null;
        if (node != null && node.GetComponent<HeatLampStation>() != null)
            SetStatus("Holding finished items for customers to pick up.");
        else if (node != null && (node.GetComponent<GrillStation>() != null || node.GetComponent<AssemblyStation>() != null))
            SetStatus("Choose what this station should produce.");
        else if (t == StationType.Register)
            SetStatus("Takes orders. Customers collect them at the Pickup Station.");
        else
            SetStatus("Production rate at the current cycle time.");
    }

    void RefreshPopup()
    {
        if (selectedStation == null) return;
        nextStationDisplayRefresh = Time.unscaledTime + StationDisplayRefreshInterval;

        if (stationTitleText != null)
            stationTitleText.text = selectedStation.DisplayName;

        bool isHeatLamp = selectedStation.GetComponent<HeatLampStation>() != null;
        bool isRegister = selectedStation.GetComponent<Register>() != null;

        // Flows own worker/output assignment — hide these controls on every station.
        if (assignWorkerButton != null) assignWorkerButton.gameObject.SetActive(false);
        if (clearWorkerButton != null) clearWorkerButton.gameObject.SetActive(false);
        if (assignOutputButton != null) assignOutputButton.gameObject.SetActive(false);
        if (clearOutputButton != null) clearOutputButton.gameObject.SetActive(false);
        if (workerListContainer != null) workerListContainer.gameObject.SetActive(false);

        if (isHeatLamp)
        {
            if (workerInfoText != null) workerInfoText.gameObject.SetActive(false);
            if (outputInfoText != null) outputInfoText.gameObject.SetActive(false);
            if (productionDiagramRoot != null) productionDiagramRoot.SetActive(false);
            if (productionRateControlRoot != null) productionRateControlRoot.SetActive(false);
        }
        else
        {
            ApplyStationRateLabels(selectedStation);
        }

        RefreshProductSection();
        bool hasOutputChoices = !isRegister && productListContainer != null
            && productListContainer.childCount > 0;
        if (isRegister)
        {
            if (productInfoText != null) productInfoText.gameObject.SetActive(false);
            if (productListContainer != null) productListContainer.gameObject.SetActive(false);
        }
        else if (productInfoText != null && hasOutputChoices)
        {
            productInfoText.text = GetItemPickerHint();
            productInfoText.gameObject.SetActive(true);
        }
        if (!recipePickerOpen && productListContainer != null)
            productListContainer.gameObject.SetActive(false);
        if (productionOutputSelectButton != null)
            productionOutputSelectButton.interactable = hasOutputChoices && !recipePickerOpen
                && !IsShiftConfigurationLocked;
        RefreshHeatLampInventory();
        RefreshStationSummary();
        ApplyPanelLayout(isHeatLamp, isRegister);
        ApplyStationPopupTheme();
    }

    void EnsureStationSummaryUI()
    {
        if (stationPopup == null || stationSummaryRoot != null) return;

        stationSummaryRoot = new GameObject("StationSummary", typeof(RectTransform), typeof(Image),
            typeof(LayoutElement), typeof(VerticalLayoutGroup));
        stationSummaryRoot.transform.SetParent(stationPopup.transform, false);
        stationSummaryRoot.GetComponent<Image>().color = GameUITheme.Surface;
        LayoutElement size = stationSummaryRoot.GetComponent<LayoutElement>();
        size.minHeight = 36f;
        size.preferredHeight = 36f;
        size.flexibleHeight = 0f;
        VerticalLayoutGroup summaryLayout = stationSummaryRoot.GetComponent<VerticalLayoutGroup>();
        summaryLayout.padding = new RectOffset(4, 4, 4, 4);
        summaryLayout.spacing = 3f;
        summaryLayout.childAlignment = TextAnchor.UpperCenter;
        summaryLayout.childControlWidth = true;
        summaryLayout.childControlHeight = true;
        summaryLayout.childForceExpandWidth = true;
        summaryLayout.childForceExpandHeight = false;

        GameObject row = new GameObject("StateButtons", typeof(RectTransform),
            typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        row.transform.SetParent(stationSummaryRoot.transform, false);
        LayoutElement rowSize = row.GetComponent<LayoutElement>();
        rowSize.minHeight = 28f;
        rowSize.preferredHeight = 28f;
        rowSize.flexibleHeight = 0f;
        HorizontalLayoutGroup rowLayout = row.GetComponent<HorizontalLayoutGroup>();
        rowLayout.spacing = 4f;
        rowLayout.childAlignment = TextAnchor.MiddleCenter;
        rowLayout.childControlWidth = true;
        rowLayout.childControlHeight = true;
        rowLayout.childForceExpandWidth = true;
        rowLayout.childForceExpandHeight = false;

        for (int i = 0; i < stationStateButtons.Length; i++)
        {
            int category = i;
            GameObject buttonObject = new GameObject("StateButton" + i,
                typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            buttonObject.transform.SetParent(row.transform, false);
            Image buttonImage = buttonObject.GetComponent<Image>();
            buttonImage.color = GameUITheme.Charcoal;
            Button button = buttonObject.GetComponent<Button>();
            button.targetGraphic = buttonImage;
            LayoutElement buttonSize = buttonObject.GetComponent<LayoutElement>();
            buttonSize.minWidth = 66f;
            buttonSize.flexibleWidth = 1f;
            buttonSize.minHeight = 28f;
            buttonSize.preferredHeight = 28f;
            buttonSize.flexibleHeight = 0f;

            GameObject labelObject = new GameObject("Label", typeof(RectTransform),
                typeof(TextMeshProUGUI));
            labelObject.transform.SetParent(buttonObject.transform, false);
            RectTransform labelRect = (RectTransform)labelObject.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(2f, 1f);
            labelRect.offsetMax = new Vector2(-2f, -1f);
            TextMeshProUGUI label = labelObject.GetComponent<TextMeshProUGUI>();
            label.fontSize = 10f;
            label.enableAutoSizing = true;
            label.fontSizeMin = 8f;
            label.fontSizeMax = 10f;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.alignment = TextAlignmentOptions.Center;
            label.fontStyle = FontStyles.Bold;
            label.raycastTarget = false;
            if (TMP_Settings.defaultFontAsset != null) label.font = TMP_Settings.defaultFontAsset;
            stationStateButtons[i] = button;
            stationStateButtonLabels[i] = label;
            button.onClick.AddListener(() => ToggleStationStateExplanation(category));
        }

        GameObject detailObject = new GameObject("StateExplanation", typeof(RectTransform),
            typeof(TextMeshProUGUI), typeof(LayoutElement));
        detailObject.transform.SetParent(stationSummaryRoot.transform, false);
        LayoutElement detailSize = detailObject.GetComponent<LayoutElement>();
        detailSize.minHeight = 44f;
        detailSize.preferredHeight = 44f;
        detailSize.flexibleHeight = 0f;
        stationStateExplanationText = detailObject.GetComponent<TextMeshProUGUI>();
        stationStateExplanationText.fontSize = 10f;
        stationStateExplanationText.textWrappingMode = TextWrappingModes.Normal;
        stationStateExplanationText.overflowMode = TextOverflowModes.Overflow;
        stationStateExplanationText.alignment = TextAlignmentOptions.Center;
        stationStateExplanationText.color = GameUITheme.TextPrimary;
        stationStateExplanationText.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null)
            stationStateExplanationText.font = TMP_Settings.defaultFontAsset;
        detailObject.SetActive(false);
    }

    void RefreshStationSummary()
    {
        EnsureStationSummaryUI();
        if (stationSummaryRoot == null || stationStateExplanationText == null) return;
        bool show = selectedStation != null
            && selectedStation.GetComponent<HeatLampStation>() == null
            && selectedStation.GetComponent<Register>() == null
            && selectedStation.GetComponent<FreezerStation>() == null
            && selectedStation.GetComponent<PantryStation>() == null;
        stationSummaryRoot.SetActive(show);
        if (!show) return;

        StationRuntimeMetrics metrics = StationRuntimeMetrics.EnsureOn(selectedStation.gameObject);
        GetStationStatePercentages(metrics, out int working, out int blocked,
            out int starved, out int idle);
        SetStationStateButton(0, "WORKING", working, "#55C9A5");
        SetStationStateButton(1, "BLOCKED", blocked, "#E27676");
        SetStationStateButton(2, "STARVED", starved, "#E2B455");
        SetStationStateButton(3, "IDLE", idle, "#B7BEC5");
    }

    internal Button TutorialStationStateTarget(int index) => stationStateButtons[index];

    void SetStationStateButton(int index, string label, int percent, string color)
    {
        if (index < 0 || index >= stationStateButtonLabels.Length
            || stationStateButtonLabels[index] == null) return;
        stationStateButtonLabels[index].text = label + "  " + percent + "%";
        if (ColorUtility.TryParseHtmlString(color, out Color parsed))
            stationStateButtonLabels[index].color = parsed;
    }

    void ToggleStationStateExplanation(int category)
    {
        if (stationStateExplanationText == null || stationSummaryRoot == null) return;
        if (expandedStationState == category)
        {
            expandedStationState = -1;
            stationStateExplanationText.gameObject.SetActive(false);
        }
        else
        {
            expandedStationState = category;
            stationStateExplanationText.text = GetStationStateExplanation(category);
            stationStateExplanationText.gameObject.SetActive(true);
        }

        LayoutElement rootSize = stationSummaryRoot.GetComponent<LayoutElement>();
        bool expanded = stationStateExplanationText.gameObject.activeSelf;
        if (rootSize != null)
        {
            rootSize.minHeight = expanded ? 84f : 36f;
            rootSize.preferredHeight = expanded ? 84f : 36f;
        }
        bool heatLamp = selectedStation != null
            && selectedStation.GetComponent<HeatLampStation>() != null;
        ApplyPanelLayout(heatLamp);
    }

    static string GetStationStateExplanation(int category)
    {
        switch (category)
        {
            case 0:
                return "Working: The station is processing items.\nA low share means it spends more time waiting.";
            case 1:
                return "Blocked: Output cannot move forward.\nCheck buffer space, route links, or worker access.";
            case 2:
                return "Starved: The station lacks recipe inputs.\nCheck upstream output and worker deliveries.";
            default:
                return "Idle: No current work needs this station.\nThis is normal when demand is low.";
        }
    }

    static void GetStationStatePercentages(StationRuntimeMetrics metrics,
        out int working, out int blocked, out int starved, out int idle)
    {
        working = blocked = starved = 0;
        idle = 100;
        if (metrics == null || metrics.TotalSeconds <= 0f) return;

        float total = metrics.TotalSeconds;
        float exactWorking = metrics.WorkingSeconds * 100f / total;
        float exactBlocked = metrics.BlockedSeconds * 100f / total;
        float exactStarved = metrics.StarvedSeconds * 100f / total;
        float exactIdle = metrics.IdleSeconds * 100f / total;
        working = Mathf.FloorToInt(exactWorking);
        blocked = Mathf.FloorToInt(exactBlocked);
        starved = Mathf.FloorToInt(exactStarved);
        idle = Mathf.FloorToInt(exactIdle);
        float workingRemainder = exactWorking - working;
        float blockedRemainder = exactBlocked - blocked;
        float starvedRemainder = exactStarved - starved;
        float idleRemainder = exactIdle - idle;
        int remainder = 100 - working - blocked - starved - idle;

        // Distribute rounding remainder to the largest fractional shares so
        // the displayed whole percentages always add to exactly 100.
        while (remainder > 0)
        {
            if (workingRemainder >= blockedRemainder
                && workingRemainder >= starvedRemainder
                && workingRemainder >= idleRemainder)
            {
                working++;
                workingRemainder = -1f;
            }
            else if (blockedRemainder >= starvedRemainder
                && blockedRemainder >= idleRemainder)
            {
                blocked++;
                blockedRemainder = -1f;
            }
            else if (starvedRemainder >= idleRemainder)
            {
                starved++;
                starvedRemainder = -1f;
            }
            else
            {
                idle++;
                idleRemainder = -1f;
            }
            remainder--;
        }
    }

    void RefreshRecipeStationRatesLive()
    {
        if (selectedStation == null) return;
        if (selectedStation.GetComponent<HeatLampStation>() != null) return;
        ApplyStationRateLabels(selectedStation);
    }

    void ApplyStationRateLabels(StationNode node)
    {
        if (node == null) return;
        // Recipe and rate setters already recalculate the station's I/O.
        // Reading its display must not force that work on every live refresh.
        node.EnsureIoDefaults();
        if (workerInfoText != null) workerInfoText.gameObject.SetActive(false);
        if (outputInfoText != null) outputInfoText.gameObject.SetActive(false);
        RefreshProductionDiagram(node);
    }

    static void TightenLabel(TextMeshProUGUI label, float height)
    {
        if (label == null) return;
        var le = label.GetComponent<LayoutElement>();
        if (le == null) le = label.gameObject.AddComponent<LayoutElement>();
        le.minHeight = height;
        le.preferredHeight = height;
        le.flexibleHeight = 0;
    }

    static string FormatPerMinute(float rate)
    {
        if (Mathf.Approximately(rate, Mathf.Round(rate))) return rate.ToString("0");
        if (rate >= 10f) return rate.ToString("0");
        return rate.ToString("0.0");
    }

    void EnsureProductionDiagramUI()
    {
        if (stationPopup == null || productionDiagramRoot != null) return;

        Transform existing = stationPopup.transform.Find("ProductionDiagram");
        if (existing != null)
            Destroy(existing.gameObject);

        productionDiagramRoot = new GameObject("ProductionDiagram", typeof(RectTransform), typeof(Image),
            typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        productionDiagramRoot.transform.SetParent(stationPopup.transform, false);
        productionDiagramRoot.transform.SetSiblingIndex(1);
        var diagramBackground = productionDiagramRoot.GetComponent<Image>();
        diagramBackground.color = Color.clear;
        diagramBackground.raycastTarget = false;

        var layout = productionDiagramRoot.GetComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(7, 7, 7, 7);
        layout.spacing = 6f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;

        var rootLayout = productionDiagramRoot.GetComponent<LayoutElement>();
        rootLayout.minHeight = 166f;
        rootLayout.preferredHeight = 166f;
        rootLayout.flexibleHeight = 0f;

        productionInputCard = CreateProductionCard(productionDiagramRoot.transform, "Input", out productionInputPreview,
            out productionInputName, out productionInputHeld, out productionInputRate);
        productionSecondInputCard = CreateProductionCard(productionDiagramRoot.transform, "Input 2",
            out productionSecondInputPreview, out productionSecondInputName, out productionSecondInputHeld,
            out productionSecondInputRate);
        productionSecondInputCard.SetActive(false);
        productionThirdInputCard = CreateProductionCard(productionDiagramRoot.transform, "Input 3",
            out productionThirdInputPreview, out productionThirdInputName, out productionThirdInputHeld,
            out productionThirdInputRate);
        productionThirdInputCard.SetActive(false);

        productionConversionRoot = new GameObject("Conversion", typeof(RectTransform),
            typeof(VerticalLayoutGroup), typeof(LayoutElement));
        productionConversionRoot.transform.SetParent(productionDiagramRoot.transform, false);
        var centerLayout = productionConversionRoot.GetComponent<VerticalLayoutGroup>();
        centerLayout.childAlignment = TextAnchor.MiddleCenter;
        centerLayout.childControlWidth = true;
        centerLayout.childControlHeight = true;
        centerLayout.childForceExpandWidth = true;
        centerLayout.childForceExpandHeight = false;
        centerLayout.spacing = 5f;
        var centerSize = productionConversionRoot.GetComponent<LayoutElement>();
        centerSize.minWidth = 42f;
        centerSize.preferredWidth = 42f;
        centerSize.flexibleWidth = 0f;

        productionArrowText = CreateDiagramText(productionConversionRoot.transform, "Arrow", ">", 30f, 40f);
        productionArrowText.color = GameUITheme.PositiveAccent;
        productionCycleText = CreateIconMetric(productionConversionRoot.transform, "CycleTime",
            timeToCompleteIcon, "0s", 44f, vertical: true);
        productionCycleText.color = GameUITheme.Accent;
        productionCycleText.fontStyle = FontStyles.Bold;
        productionOutputCard = CreateProductionCard(productionDiagramRoot.transform, "Output", out productionOutputPreview,
            out productionOutputName, out productionOutputHeld, out productionOutputRate);
        productionOutputSelectButton = productionOutputCard.AddComponent<Button>();
        productionOutputSelectButton.targetGraphic = productionOutputCard.GetComponent<Image>();
        productionOutputSelectButton.onClick.AddListener(OpenRecipePicker);
        productionDiagramRoot.SetActive(false);
        EnsureProductionRateControls();
    }

    void EnsureProductionRateControls()
    {
        if (stationPopup == null || productionRateControlRoot != null) return;

        productionRateControlRoot = new GameObject("ProductionRateControls", typeof(RectTransform),
            typeof(Image), typeof(VerticalLayoutGroup), typeof(LayoutElement));
        productionRateControlRoot.transform.SetParent(stationPopup.transform, false);
        productionRateControlRoot.transform.SetSiblingIndex(2);
        productionRateControlRoot.GetComponent<Image>().color = GameUITheme.Surface;
        var rootLayout = productionRateControlRoot.GetComponent<VerticalLayoutGroup>();
        rootLayout.padding = new RectOffset(7, 7, 4, 4);
        rootLayout.spacing = 2f;
        rootLayout.childAlignment = TextAnchor.MiddleCenter;
        rootLayout.childControlWidth = true;
        rootLayout.childControlHeight = true;
        rootLayout.childForceExpandWidth = true;
        rootLayout.childForceExpandHeight = false;
        var rootSize = productionRateControlRoot.GetComponent<LayoutElement>();
        rootSize.minHeight = 36f;
        rootSize.preferredHeight = 36f;
        rootSize.flexibleHeight = 0f;

        GameObject row = new GameObject("RateControlRow", typeof(RectTransform),
            typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        row.transform.SetParent(productionRateControlRoot.transform, false);
        var rowLayout = row.GetComponent<HorizontalLayoutGroup>();
        rowLayout.spacing = 6f;
        rowLayout.childAlignment = TextAnchor.MiddleCenter;
        rowLayout.childControlWidth = true;
        rowLayout.childControlHeight = true;
        rowLayout.childForceExpandWidth = false;
        rowLayout.childForceExpandHeight = true;
        var rowSize = row.GetComponent<LayoutElement>();
        rowSize.minHeight = 26f;
        rowSize.preferredHeight = 26f;
        rowSize.flexibleHeight = 0f;

        TextMeshProUGUI targetLabel = CreateDiagramText(row.transform, "TargetLabel",
            "TARGET / MIN", 11f, 24f);
        targetLabel.fontStyle = FontStyles.Bold;
        targetLabel.color = GameUITheme.Accent;
        var targetLabelSize = targetLabel.GetComponent<LayoutElement>();
        targetLabelSize.minWidth = 80f;
        targetLabelSize.preferredWidth = 80f;
        targetLabelSize.flexibleWidth = 0f;

        productionTargetRateInput = CreateProductionRateInput(row.transform);
        var targetInputSize = productionTargetRateInput.GetComponent<LayoutElement>();
        targetInputSize.minWidth = 62f;
        targetInputSize.preferredWidth = 70f;
        targetInputSize.flexibleWidth = 0f;

        productionRateSlider = CreateProductionRateSlider(row.transform);

        productionRatePercentText = CreateDiagramText(row.transform, "ClockSpeed", "100%", 11f, 24f);
        productionRatePercentText.fontStyle = FontStyles.Bold;
        productionRatePercentText.color = GameUITheme.TextPrimary;
        var percentSize = productionRatePercentText.GetComponent<LayoutElement>();
        percentSize.minWidth = 44f;
        percentSize.preferredWidth = 48f;
        percentSize.flexibleWidth = 0f;

        productionTargetRateInput.onEndEdit.AddListener(HandleTargetRateSubmitted);
        productionRateSlider.onValueChanged.AddListener(HandleProductionRateSliderChanged);
    }

    TMP_InputField CreateProductionRateInput(Transform parent)
    {
        var fieldObject = new GameObject("TargetRateInput", typeof(RectTransform),
            typeof(Image), typeof(TMP_InputField), typeof(LayoutElement));
        fieldObject.transform.SetParent(parent, false);
        Image background = fieldObject.GetComponent<Image>();
        background.color = GameUITheme.Charcoal;
        background.raycastTarget = true;

        var textArea = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
        textArea.transform.SetParent(fieldObject.transform, false);
        RectTransform areaRect = (RectTransform)textArea.transform;
        areaRect.anchorMin = Vector2.zero;
        areaRect.anchorMax = Vector2.one;
        areaRect.offsetMin = new Vector2(4f, 2f);
        areaRect.offsetMax = new Vector2(-4f, -2f);

        var textObject = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
        textObject.transform.SetParent(textArea.transform, false);
        RectTransform textRect = (RectTransform)textObject.transform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;
        TextMeshProUGUI text = textObject.GetComponent<TextMeshProUGUI>();
        text.fontSize = 12f;
        text.alignment = TextAlignmentOptions.Center;
        text.color = GameUITheme.TextPrimary;
        text.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;

        var placeholderObject = new GameObject("Placeholder", typeof(RectTransform), typeof(TextMeshProUGUI));
        placeholderObject.transform.SetParent(textArea.transform, false);
        RectTransform placeholderRect = (RectTransform)placeholderObject.transform;
        placeholderRect.anchorMin = Vector2.zero;
        placeholderRect.anchorMax = Vector2.one;
        placeholderRect.offsetMin = Vector2.zero;
        placeholderRect.offsetMax = Vector2.zero;
        TextMeshProUGUI placeholder = placeholderObject.GetComponent<TextMeshProUGUI>();
        placeholder.text = "items/min";
        placeholder.fontSize = 10f;
        placeholder.alignment = TextAlignmentOptions.Center;
        placeholder.color = GameUITheme.TextSecondary;
        placeholder.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) placeholder.font = TMP_Settings.defaultFontAsset;

        TMP_InputField field = fieldObject.GetComponent<TMP_InputField>();
        field.textViewport = areaRect;
        field.textComponent = text;
        field.placeholder = placeholder;
        field.targetGraphic = background;
        field.contentType = TMP_InputField.ContentType.IntegerNumber;
        field.lineType = TMP_InputField.LineType.SingleLine;
        field.SetTextWithoutNotify("5");
        return field;
    }

    Slider CreateProductionRateSlider(Transform parent)
    {
        var sliderObject = new GameObject("ClockSpeedSlider", typeof(RectTransform),
            typeof(Image), typeof(Slider), typeof(LayoutElement));
        sliderObject.transform.SetParent(parent, false);
        sliderObject.GetComponent<Image>().color = GameUITheme.Charcoal;
        var size = sliderObject.GetComponent<LayoutElement>();
        size.minWidth = 70f;
        size.preferredWidth = 110f;
        size.flexibleWidth = 1f;
        size.minHeight = 20f;
        size.preferredHeight = 20f;
        size.flexibleHeight = 0f;

        var slideAreaObject = new GameObject("Handle Slide Area", typeof(RectTransform));
        slideAreaObject.transform.SetParent(sliderObject.transform, false);
        RectTransform slideAreaRect = (RectTransform)slideAreaObject.transform;
        slideAreaRect.anchorMin = Vector2.zero;
        slideAreaRect.anchorMax = Vector2.one;
        slideAreaRect.offsetMin = new Vector2(7f, 0f);
        slideAreaRect.offsetMax = new Vector2(-7f, 0f);

        var handleObject = new GameObject("Handle", typeof(RectTransform), typeof(Image));
        handleObject.transform.SetParent(slideAreaObject.transform, false);
        RectTransform handleRect = (RectTransform)handleObject.transform;
        handleRect.anchorMin = new Vector2(0.5f, 0.5f);
        handleRect.anchorMax = new Vector2(0.5f, 0.5f);
        handleRect.pivot = new Vector2(0.5f, 0.5f);
        handleRect.sizeDelta = new Vector2(14f, 16f);
        Image handleImage = handleObject.GetComponent<Image>();
        handleImage.color = GameUITheme.PositiveAccent;
        handleImage.raycastTarget = true;

        Slider slider = sliderObject.GetComponent<Slider>();
        slider.minValue = StationNode.MinimumProductionRatePercent;
        slider.maxValue = StationNode.MaximumProductionRatePercent;
        slider.wholeNumbers = true;
        slider.direction = Slider.Direction.LeftToRight;
        slider.handleRect = handleRect;
        slider.targetGraphic = handleImage;
        slider.SetValueWithoutNotify(100f);
        return slider;
    }

    GameObject CreateProductionCard(Transform parent, string heading, out RawImage preview,
        out TextMeshProUGUI itemName, out TextMeshProUGUI heldCount, out TextMeshProUGUI rate)
    {
        var card = new GameObject(heading + "Card", typeof(RectTransform), typeof(Image),
            typeof(VerticalLayoutGroup), typeof(LayoutElement));
        card.transform.SetParent(parent, false);
        card.GetComponent<Image>().color = GameUITheme.Surface;
        var size = card.GetComponent<LayoutElement>();
        size.minWidth = 98f;
        size.preferredWidth = 104f;
        size.flexibleWidth = 1f;

        var layout = card.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(5, 5, 4, 5);
        layout.spacing = 2f;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        TextMeshProUGUI title = CreateDiagramText(card.transform, "Heading", string.Empty, 10f, 22f);
        title.fontStyle = FontStyles.Bold;
        title.color = GameUITheme.Accent;
        title.enableAutoSizing = true;
        title.fontSizeMin = 8f;
        title.fontSizeMax = 10f;
        title.textWrappingMode = TextWrappingModes.Normal;

        var previewFrame = new GameObject("PreviewFrame", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
        previewFrame.transform.SetParent(card.transform, false);
        previewFrame.GetComponent<Image>().color = GameUITheme.Charcoal;
        var previewSize = previewFrame.GetComponent<LayoutElement>();
        previewSize.minHeight = 68f;
        previewSize.preferredHeight = 68f;
        previewSize.flexibleHeight = 0f;

        var previewObject = new GameObject("Preview", typeof(RectTransform), typeof(RawImage),
            typeof(AspectRatioFitter));
        previewObject.transform.SetParent(previewFrame.transform, false);
        preview = previewObject.GetComponent<RawImage>();
        preview.color = Color.white;
        preview.raycastTarget = false;
        var previewFitter = previewObject.GetComponent<AspectRatioFitter>();
        previewFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        previewFitter.aspectRatio = 1f;

        itemName = title;
        heldCount = CreateDiagramText(card.transform, "HeldCount",
            "HELD 0/" + StationBufferLimits.PerItem, 9f, 15f);
        heldCount.color = GameUITheme.TextSecondary;
        rate = CreateDiagramText(card.transform, "Rate", "0/min", 11f, 34f);
        rate.fontStyle = FontStyles.Bold;
        rate.color = GameUITheme.PositiveAccent;
        return card;
    }

    static TextMeshProUGUI CreateIconMetric(Transform parent, string objectName, Texture icon,
        string value, float height, bool vertical)
    {
        var root = new GameObject(objectName, typeof(RectTransform), typeof(LayoutElement));
        root.transform.SetParent(parent, false);
        var rootSize = root.GetComponent<LayoutElement>();
        rootSize.minHeight = height;
        rootSize.preferredHeight = height;
        rootSize.flexibleHeight = 0f;

        if (vertical)
        {
            var layout = root.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 1f;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
        }
        else
        {
            var layout = root.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 4f;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
        }

        var iconObject = new GameObject("Icon", typeof(RectTransform), typeof(RawImage), typeof(LayoutElement));
        iconObject.transform.SetParent(root.transform, false);
        var image = iconObject.GetComponent<RawImage>();
        Texture metricIcon = icon;
        if (metricIcon == null)
        {
            GameIconId iconId = objectName == "Efficiency"
                ? GameIconId.Analytics : GameIconId.FastForward;
            Sprite fallback = GameIconLibrary.GetSprite(iconId);
            metricIcon = fallback != null ? fallback.texture : null;
        }
        image.texture = metricIcon;
        image.uvRect = metricIcon != null
            ? new Rect(0.18f, 0.18f, 0.64f, 0.64f)
            : new Rect(0f, 0f, 1f, 1f);
        image.color = metricIcon != null ? Color.white : Color.clear;
        image.raycastTarget = false;
        var iconSize = iconObject.GetComponent<LayoutElement>();
        float iconDimension = metricIcon != null ? (vertical ? 24f : 18f) : 0f;
        iconSize.minWidth = iconDimension;
        iconSize.preferredWidth = iconDimension;
        iconSize.minHeight = iconDimension;
        iconSize.preferredHeight = iconDimension;

        TextMeshProUGUI text = CreateDiagramText(root.transform, "Value", value, 11f,
            vertical ? 18f : height);
        return text;
    }

    static TextMeshProUGUI CreateDiagramText(Transform parent, string objectName, string value,
        float fontSize, float height)
    {
        var go = new GameObject(objectName, typeof(RectTransform), typeof(TextMeshProUGUI), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        var text = go.GetComponent<TextMeshProUGUI>();
        text.text = value;
        text.fontSize = fontSize;
        text.alignment = TextAlignmentOptions.Center;
        text.color = Color.white;
        text.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) text.font = TMP_Settings.defaultFontAsset;
        var size = go.GetComponent<LayoutElement>();
        size.minHeight = height;
        size.preferredHeight = height;
        size.flexibleHeight = 0f;
        return text;
    }

    void RefreshProductionDiagram(StationNode node)
    {
        EnsureProductionDiagramUI();
        if (productionDiagramRoot == null || node == null) return;

        GameObject inputPrefab = null;
        GameObject secondInputPrefab = null;
        GameObject thirdInputPrefab = null;
        GameObject outputPrefab = null;
        string inputName = string.IsNullOrEmpty(node.inputUnit) || node.inputUnit == "-"
            ? "Kitchen stock" : ToTitleCase(node.inputUnit);
        string secondInputName = string.Empty;
        string thirdInputName = string.Empty;
        string outputName = string.IsNullOrEmpty(node.outputUnit)
            ? "Items" : ToTitleCase(node.outputUnit);
        ItemDefinition inputItem = null;
        ItemDefinition secondInputItem = null;
        ItemDefinition thirdInputItem = null;
        ItemDefinition outputItem = null;
        float inputRate = node.HasInputAmount ? node.inputAmountPerMinute : node.outputAmountPerMinute;
        float secondInputRate = inputRate;
        float thirdInputRate = inputRate;
        bool hasTwoInputs = false;
        bool hasThreeInputs = false;
        float cycleSeconds = 0f;

        var freezer = node.GetComponent<FreezerStation>();
        var grill = node.GetComponent<GrillStation>();
        var assembly = node.GetComponent<AssemblyStation>();
        var cutting = node.GetComponent<CuttingStation>();
        var fryer = node.GetComponent<FryerStation>();
        var drink = node.GetComponent<DrinkStation>();
        var pantry = node.GetComponent<PantryStation>();
        var register = node.GetComponent<Register>();

        bool outputOnly = false;
        CustomerOrderConfig modelConfig = ProductionManager.Instance != null
            ? ProductionManager.Instance.orderConfig : null;
        GameObject rawPattyModel = modelConfig != null && modelConfig.rawPattyIngredient != null
            && modelConfig.rawPattyIngredient.prefab != null
            ? modelConfig.rawPattyIngredient.prefab : rawPattyPreviewPrefab;
        GameObject cookedPattyModel = modelConfig != null && modelConfig.cookedPattyIngredient != null
            && modelConfig.cookedPattyIngredient.prefab != null
            ? modelConfig.cookedPattyIngredient.prefab : cookedPattyPreviewPrefab;
        if (register != null)
        {
            outputName = "Customer Orders";
            cycleSeconds = 60f / Register.MaxOrdersPerMinute;
            outputOnly = true;
        }
        else if (freezer != null)
        {
            ItemDefinition stored = freezer.selectedItem;
            outputItem = stored;
            outputPrefab = stored != null && stored.prefab != null ? stored.prefab : rawPattyModel;
            outputName = stored != null ? DisplayItemName(stored) : "Select ingredient";
            cycleSeconds = StationOutputRateLimiter.SecondsPerItem(node.outputAmountPerMinute);
            outputOnly = true;
        }
        else if (grill != null)
        {
            ItemDefinition grillInput = grill.GetSelectedInput();
            ItemDefinition grillSecondaryInput = grill.GetSelectedSecondaryInput();
            ItemDefinition grillOutput = grill.GetSelectedOutput();
            inputItem = grillInput;
            secondInputItem = grillSecondaryInput;
            outputItem = grillOutput;
            inputPrefab = grillInput != null && grillInput.prefab != null ? grillInput.prefab : rawPattyModel;
            outputPrefab = grillOutput != null && grillOutput.prefab != null ? grillOutput.prefab : cookedPattyModel;
            inputName = grillInput != null ? DisplayItemName(grillInput) : "Select recipe";
            inputRate = node.outputAmountPerMinute;
            if (grillSecondaryInput != null)
            {
                secondInputPrefab = grillSecondaryInput.prefab;
                secondInputName = DisplayItemName(grillSecondaryInput);
                secondInputRate = node.outputAmountPerMinute;
            }
            outputName = grillOutput != null ? DisplayItemName(grillOutput) : "Select recipe";
            cycleSeconds = grill.EffectiveProcessTimeSeconds;
        }
        else if (assembly != null)
        {
            AssemblyRecipeDefinition recipe = assembly.GetSelectedRecipe();
            inputPrefab = null;
            secondInputPrefab = null;
            thirdInputPrefab = null;
            inputRate = 0f;
            secondInputRate = 0f;
            thirdInputRate = 0f;
            inputName = "Select recipe";
            secondInputName = string.Empty;
            thirdInputName = string.Empty;

            if (recipe != null)
            {
                int inputIndex = 0;
                if (recipe.RequiresProcessedInput)
                {
                    if (inputIndex == 0) inputItem = recipe.processedInput;
                    else if (inputIndex == 1) secondInputItem = recipe.processedInput;
                    else thirdInputItem = recipe.processedInput;
                    AddAssemblyDiagramInput(recipe.processedInput, recipe.processedInputName,
                        recipe.processedInputAmount, node.outputAmountPerMinute, ref inputIndex,
                        ref inputPrefab, ref inputName, ref inputRate, ref secondInputPrefab,
                        ref secondInputName, ref secondInputRate, ref thirdInputPrefab,
                        ref thirdInputName, ref thirdInputRate);
                }
                if (recipe.pantryInput != null)
                {
                    if (inputIndex == 0) inputItem = recipe.pantryInput;
                    else if (inputIndex == 1) secondInputItem = recipe.pantryInput;
                    else thirdInputItem = recipe.pantryInput;
                    AddAssemblyDiagramInput(recipe.pantryInput, null, recipe.pantryInputAmount,
                        node.outputAmountPerMinute, ref inputIndex, ref inputPrefab, ref inputName,
                        ref inputRate, ref secondInputPrefab, ref secondInputName,
                        ref secondInputRate, ref thirdInputPrefab, ref thirdInputName,
                        ref thirdInputRate);
                }
                if (recipe.thirdInput != null)
                {
                    if (inputIndex == 0) inputItem = recipe.thirdInput;
                    else if (inputIndex == 1) secondInputItem = recipe.thirdInput;
                    else thirdInputItem = recipe.thirdInput;
                    AddAssemblyDiagramInput(recipe.thirdInput, null, recipe.thirdInputAmount,
                        node.outputAmountPerMinute, ref inputIndex, ref inputPrefab, ref inputName,
                        ref inputRate, ref secondInputPrefab, ref secondInputName,
                        ref secondInputRate, ref thirdInputPrefab, ref thirdInputName,
                        ref thirdInputRate);
                }
                hasTwoInputs = inputIndex >= 2;
                hasThreeInputs = inputIndex >= 3;
            }

            outputPrefab = recipe != null && recipe.output != null
                ? (recipe.output.prefab ?? GetPickupPreviewPrefab(recipe.output))
                : burgerPreviewPrefab;
            outputItem = recipe != null ? recipe.output : assembly.selectedProduct;
            outputName = recipe != null ? recipe.DisplayName
                : (assembly.selectedProduct != null ? DisplayItemName(assembly.selectedProduct) : "Burger");
            cycleSeconds = assembly.EffectiveProcessTimeSeconds;
        }
        else if (cutting != null)
        {
            CuttingRecipeDefinition recipe = cutting.GetSelectedRecipe();
            inputItem = recipe != null ? recipe.input : null;
            outputItem = recipe != null ? recipe.output : null;
            inputPrefab = recipe != null && recipe.input != null ? recipe.input.prefab : null;
            outputPrefab = recipe != null && recipe.output != null ? recipe.output.prefab : null;
            inputName = recipe != null ? DisplayItemName(recipe.input) : "Select ingredient";
            outputName = recipe != null ? recipe.DisplayName : "Select recipe";
            cycleSeconds = cutting.EffectiveProcessTimeSeconds;
        }
        else if (fryer != null)
        {
            ItemDefinition fryerOutput = fryer.GetSelectedOutput();
            StationProcessingRecipeDefinition fryerRecipe = modelConfig != null
                ? modelConfig.GetFryerRecipe(fryerOutput) : null;
            ItemDefinition fryerInput = fryerRecipe != null ? fryerRecipe.input : null;
            inputItem = fryerInput;
            outputItem = fryerOutput;
            inputPrefab = fryerInput != null && fryerInput.prefab != null
                ? fryerInput.prefab : rawFriesPreviewPrefab;
            outputPrefab = fryerOutput != null && fryerOutput.prefab != null
                ? fryerOutput.prefab : cookedFriesPreviewPrefab;
            inputName = fryerInput != null ? DisplayItemName(fryerInput) : "Potato slices";
            outputName = fryerOutput != null ? DisplayItemName(fryerOutput) : "Cooked Potato Slices";
            cycleSeconds = fryer.EffectiveProcessTimeSeconds;
        }
        else if (drink != null)
        {
            outputPrefab = drinkPreviewPrefab;
            outputName = "Drinks";
            outputItem = modelConfig != null ? modelConfig.drinkItem : null;
            cycleSeconds = StationNode.GetEffectiveCycleSeconds(drink, drink.processTimeSeconds);
            outputOnly = true;
        }
        else if (pantry != null)
        {
            ItemDefinition stored = pantry.selectedItem;
            outputItem = stored;
            outputPrefab = stored != null ? stored.prefab : null;
            outputName = stored != null ? DisplayItemName(stored) : "Not selected";
            cycleSeconds = StationOutputRateLimiter.SecondsPerItem(node.outputAmountPerMinute);
            outputOnly = true;
        }
        else
        {
            productionDiagramRoot.SetActive(false);
            return;
        }

        productionDiagramRoot.SetActive(true);
        hasTwoInputs = hasTwoInputs
            || (grill != null && grill.GetSelectedSecondaryInput() != null);
        hasThreeInputs = hasThreeInputs
            || (assembly != null && assembly.GetSelectedRecipe()?.thirdInput != null);
        SetProductionDiagramMode(outputOnly, hasTwoInputs, hasThreeInputs);
        if (register != null)
        {
            // Registers have no item preview or recipe selection. Collapse the
            // manufacturing diagram into a small service-capacity card.
            Transform previewFrame = productionOutputPreview != null
                ? productionOutputPreview.transform.parent : null;
            if (previewFrame != null) previewFrame.gameObject.SetActive(false);
            if (productionConversionRoot != null) productionConversionRoot.SetActive(false);
            LayoutElement diagramSize = productionDiagramRoot.GetComponent<LayoutElement>();
            if (diagramSize != null)
            {
                diagramSize.minHeight = 72f;
                diagramSize.preferredHeight = 72f;
                diagramSize.flexibleHeight = 0f;
            }
            LayoutElement outputSize = productionOutputCard.GetComponent<LayoutElement>();
            if (outputSize != null)
            {
                outputSize.minWidth = 250f;
                outputSize.preferredWidth = 280f;
                outputSize.flexibleWidth = 0f;
            }
            if (productionOutputSelectButton != null)
                productionOutputSelectButton.interactable = false;
        }
        else if (productionOutputPreview != null && productionOutputPreview.transform.parent != null)
        {
            productionOutputPreview.transform.parent.gameObject.SetActive(true);
        }
        if (!outputOnly)
            SetDiagramPreview(productionInputPreview, inputPrefab, inputName);
        if (hasTwoInputs)
            SetDiagramPreview(productionSecondInputPreview, secondInputPrefab, secondInputName);
        if (hasThreeInputs)
            SetDiagramPreview(productionThirdInputPreview, thirdInputPrefab, thirdInputName);
        SetDiagramPreview(productionOutputPreview, outputPrefab, outputName);
        if (!outputOnly)
        {
            productionInputName.text = inputName;
            productionInputHeld.text = FormatHeldCount(GetStationItemCount(node, inputItem, false));
            productionInputRate.text = FormatPerMinute(inputRate) + "/min";
        }
        if (hasTwoInputs)
        {
            productionSecondInputName.text = secondInputName;
            productionSecondInputHeld.text = FormatHeldCount(GetStationItemCount(node, secondInputItem, false));
            productionSecondInputRate.text = FormatPerMinute(secondInputRate) + "/min";
        }
        if (hasThreeInputs)
        {
            productionThirdInputName.text = thirdInputName;
            productionThirdInputHeld.text = FormatHeldCount(GetStationItemCount(node, thirdInputItem, false));
            productionThirdInputRate.text = FormatPerMinute(thirdInputRate) + "/min";
        }
        productionOutputName.text = outputName;
        if (register != null)
        {
            productionOutputHeld.text = "QUEUE " + register.QueueCount;
            productionOutputRate.text = "ACTUAL "
                + FormatPerMinute(register.AcceptedOrdersPerMinute) + "/min\nMAX "
                + FormatPerMinute(Register.MaxOrdersPerMinute) + "/min";
            if (productionRateControlRoot != null)
                productionRateControlRoot.SetActive(false);
            productionCycleText.text = FormatSeconds(cycleSeconds) + "s/order";
        }
        else
        {
            productionOutputHeld.text = FormatHeldCount(GetStationItemCount(node, outputItem, true));
            float baseRate = node.BaseOutputAmountPerMinute;
            StationRuntimeMetrics runtimeMetrics = StationRuntimeMetrics.EnsureOn(node.gameObject);
            float actualRate = runtimeMetrics != null ? runtimeMetrics.ActualOutputPerMinute : 0f;
            productionOutputRate.text = "<color=#B7BEC5>ACTUAL</color> "
                + FormatPerMinute(actualRate) + "/min";
            RefreshProductionRateControls(node, baseRate);
            productionCycleText.text = FormatSeconds(cycleSeconds) + "s";
        }
    }

    static string FormatHeldCount(int count) => count < 0
        ? "HELD -"
        : "HELD " + count + "/" + StationBufferLimits.PerItem;

    static int GetStationItemCount(StationNode node, ItemDefinition item, bool output)
    {
        if (node == null) return -1;
        if (item == null)
        {
            AssemblyStation assembly = node.GetComponent<AssemblyStation>();
            if (!output && assembly != null
                && assembly.GetSelectedRecipe() is AssemblyRecipeDefinition recipe
                && recipe.RequiresProcessedInput && recipe.processedInput == null)
                return assembly.GetHeldInputCount(null);
            return -1;
        }

        MonoBehaviour station = (MonoBehaviour)node.GetComponent<GrillStation>()
            ?? (MonoBehaviour)node.GetComponent<FryerStation>()
            ?? (MonoBehaviour)node.GetComponent<CuttingStation>()
            ?? (MonoBehaviour)node.GetComponent<AssemblyStation>()
            ?? (MonoBehaviour)node.GetComponent<FreezerStation>()
            ?? (MonoBehaviour)node.GetComponent<HeatLampStation>();
        if (!output)
        {
            GrillStation grill = node.GetComponent<GrillStation>();
            if (grill != null) return grill.GetHeldInputCount(item);
            FryerStation fryer = node.GetComponent<FryerStation>();
            if (fryer != null) return fryer.GetHeldInputCount(item);
            CuttingStation cutting = node.GetComponent<CuttingStation>();
            if (cutting != null) return cutting.GetHeldInputCount(item);
            AssemblyStation assembly = node.GetComponent<AssemblyStation>();
            if (assembly != null) return assembly.GetHeldInputCount(item);
        }
        if (station is IStationBuffer buffer)
            return output ? buffer.GetOutputCount(item) : buffer.GetInputCount(item);

        if (node.GetComponent<PantryStation>() != null || node.GetComponent<DrinkStation>() != null)
        {
            KitchenInventory inventory = KitchenInventory.Instance;
            return inventory != null ? inventory.GetCount(item) : 0;
        }

        return -1;
    }

    void RefreshProductionRateControls(StationNode node, float baseRate)
    {
        if (productionRateControlRoot == null) return;
        bool show = node != null && node.SupportsProductionRateControl && baseRate > 0.001f;
        productionRateControlRoot.SetActive(show);
        if (!show) return;

        // CollapseInactiveLayout zeros hidden elements. Restore this row's
        // measured height whenever a station makes it visible again.
        LayoutElement rootSize = productionRateControlRoot.GetComponent<LayoutElement>();
        if (rootSize != null)
        {
            rootSize.minHeight = 36f;
            rootSize.preferredHeight = 36f;
            rootSize.flexibleHeight = 0f;
        }

        syncingProductionRateControls = true;
        float maxRate = Mathf.Floor(baseRate / StationNode.ProductionRateStepPerMinute + 0.0001f)
            * StationNode.ProductionRateStepPerMinute;
        if (maxRate <= 0.001f)
            maxRate = baseRate;
        float minRate = Mathf.Min(StationNode.ProductionRateStepPerMinute, maxRate);
        productionRateSlider.minValue = minRate;
        productionRateSlider.maxValue = maxRate;
        productionRateSlider.wholeNumbers = maxRate >= StationNode.ProductionRateStepPerMinute;
        productionRateSlider.SetValueWithoutNotify(node.outputAmountPerMinute);
        productionRatePercentText.text = node.ProductionRatePercent.ToString("0.#") + "%";
        if (productionTargetRateInput != null && !productionTargetRateInput.isFocused)
            productionTargetRateInput.SetTextWithoutNotify(node.outputAmountPerMinute.ToString("0"));
        syncingProductionRateControls = false;
    }

    void HandleProductionRateSliderChanged(float targetRate)
    {
        if (syncingProductionRateControls || selectedStation == null) return;
        selectedStation.SetTargetOutputPerMinute(targetRate);
        RefreshRecipeStationRatesLive();
        RefreshStationSummary();
    }

    void HandleTargetRateSubmitted(string text)
    {
        if (selectedStation == null || !selectedStation.SupportsProductionRateControl) return;
        if (float.TryParse(text, out float targetRate))
            selectedStation.SetTargetOutputPerMinute(targetRate);
        RefreshRecipeStationRatesLive();
        RefreshStationSummary();
    }

    static void AddAssemblyDiagramInput(ItemDefinition item, string configuredName, int amountPerOutput,
        float outputRate, ref int inputIndex, ref GameObject firstPrefab, ref string firstName,
        ref float firstRate, ref GameObject secondPrefab, ref string secondName, ref float secondRate,
        ref GameObject thirdPrefab, ref string thirdName, ref float thirdRate)
    {
        if (item == null || inputIndex >= 3) return;
        string name = !string.IsNullOrWhiteSpace(configuredName)
            ? configuredName : DisplayItemName(item);
        float rate = outputRate * Mathf.Max(1, amountPerOutput);
        switch (inputIndex++)
        {
            case 0:
                firstPrefab = item.prefab;
                firstName = name;
                firstRate = rate;
                break;
            case 1:
                secondPrefab = item.prefab;
                secondName = name;
                secondRate = rate;
                break;
            case 2:
                thirdPrefab = item.prefab;
                thirdName = name;
                thirdRate = rate;
                break;
        }
    }

    void SetProductionDiagramMode(bool outputOnly, bool twoInputs = false, bool threeInputs = false)
    {
        var diagramSize = productionDiagramRoot != null
            ? productionDiagramRoot.GetComponent<LayoutElement>() : null;
        if (diagramModeValid && diagramOutputOnly == outputOnly
            && diagramTwoInputs == twoInputs && diagramThreeInputs == threeInputs
            && diagramSize != null && diagramSize.minHeight == 166f)
            return;
        diagramModeValid = true;
        diagramOutputOnly = outputOnly;
        diagramTwoInputs = twoInputs;
        diagramThreeInputs = threeInputs;
        if (diagramSize != null)
        {
            diagramSize.minHeight = 166f;
            diagramSize.preferredHeight = 166f;
            diagramSize.flexibleHeight = 0f;
        }

        if (productionInputCard != null) productionInputCard.SetActive(!outputOnly);
        if (productionSecondInputCard != null) productionSecondInputCard.SetActive(!outputOnly && twoInputs);
        if (productionThirdInputCard != null) productionThirdInputCard.SetActive(!outputOnly && threeInputs);
        if (productionConversionRoot != null) productionConversionRoot.SetActive(true);
        if (productionArrowText != null) productionArrowText.gameObject.SetActive(!outputOnly);
        if (productionOutputCard == null) return;

        var outputSize = productionOutputCard.GetComponent<LayoutElement>();
        if (outputSize == null) return;
        outputSize.minWidth = outputOnly ? 150f : 98f;
        outputSize.preferredWidth = outputOnly ? 180f : 104f;
        outputSize.flexibleWidth = outputOnly ? 0f : 1f;

        float inputMin = threeInputs ? 88f : (twoInputs ? 108f : 118f);
        float inputPreferred = threeInputs ? 96f : (twoInputs ? 120f : 132f);
        SetProductionCardWidth(productionInputCard, inputMin, inputPreferred);
        SetProductionCardWidth(productionSecondInputCard, inputMin, inputPreferred);
        SetProductionCardWidth(productionThirdInputCard, inputMin, inputPreferred);
    }

    static void SetProductionCardWidth(GameObject card, float min, float preferred)
    {
        if (card == null) return;
        LayoutElement size = card.GetComponent<LayoutElement>();
        if (size == null) return;
        size.minWidth = min;
        size.preferredWidth = preferred;
        size.flexibleWidth = 1f;
    }

    void SetDiagramPreview(RawImage image, GameObject prefab, string label)
    {
        if (image == null) return;
        // Recipe picker cards are transient; only retain references to the
        // fixed production/stock previews owned by this controller.
        bool cachePreview = image == productionInputPreview || image == productionSecondInputPreview
            || image == productionThirdInputPreview || image == productionOutputPreview
            || System.Array.IndexOf(pickupSlotPreviews, image) >= 0;
        if (cachePreview && diagramPreviewPrefabs.TryGetValue(image, out GameObject previousPrefab)
            && previousPrefab == prefab && diagramPreviewLabels.TryGetValue(image, out string previousLabel)
            && previousLabel == label && (prefab == null || image.texture != null))
            return;
        if (cachePreview)
        {
            diagramPreviewPrefabs[image] = prefab;
            diagramPreviewLabels[image] = label;
        }
        image.texture = prefab != null ? ItemPreviewThumbnails.GetPrefab(prefab, label) : null;
        image.color = image.texture != null ? Color.white : new Color(1f, 1f, 1f, 0.08f);
        var fitter = image.GetComponent<AspectRatioFitter>();
        if (fitter != null && image.texture != null && image.texture.height > 0)
            fitter.aspectRatio = (float)image.texture.width / image.texture.height;
    }

    static string DisplayItemName(ItemDefinition item)
    {
        if (item == null) return "Item";
        return !string.IsNullOrEmpty(item.itemName) ? item.itemName : item.name;
    }

    static string ToTitleCase(string value)
    {
        if (string.IsNullOrEmpty(value)) return "Items";
        return char.ToUpperInvariant(value[0]) + value.Substring(1);
    }

    static string FormatSeconds(float seconds)
    {
        return Mathf.Approximately(seconds, Mathf.Round(seconds))
            ? seconds.ToString("0") : seconds.ToString("0.0");
    }

    void ApplyPopupLayout(RectTransform rt, float width, float height)
    {
        if (rt == null) return;
        rt.anchorMin = new Vector2(popupAnchor.x, 0.5f);
        rt.anchorMax = new Vector2(popupAnchor.x, 0.5f);
        rt.pivot = new Vector2(popupPivot.x, 0.5f);
        rt.anchoredPosition = new Vector2(popupAnchoredPosition.x, popupAnchoredPosition.y);
        rt.sizeDelta = new Vector2(width, height);
    }

    void ApplyPanelLayout(bool heatLampCompact, bool registerCompact = false)
    {
        if (stationPopup == null) return;

        bool hasRecipeControls = !recipePickerOpen && productListContainer != null
            && productListContainer.gameObject.activeSelf;

        var rt = (RectTransform)stationPopup.transform;
        rt.localScale = Vector3.one;
        CenterPopupVertically(rt);
        var vlg = stationPopup.GetComponent<VerticalLayoutGroup>();
        if (vlg != null)
        {
            vlg.padding = new RectOffset(12, 12, 10, 10);
            vlg.spacing = 6;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;
        }

        // Collapse leftover assign-button space and worker list.
        CollapseInactiveLayout(assignWorkerButton != null ? assignWorkerButton.gameObject : null);
        CollapseInactiveLayout(clearWorkerButton != null ? clearWorkerButton.gameObject : null);
        CollapseInactiveLayout(assignOutputButton != null ? assignOutputButton.gameObject : null);
        CollapseInactiveLayout(clearOutputButton != null ? clearOutputButton.gameObject : null);
        CollapseInactiveLayout(workerListContainer != null ? workerListContainer.gameObject : null);
        CollapseInactiveLayout(workerInfoText != null ? workerInfoText.gameObject : null);
        CollapseInactiveLayout(productInfoText != null ? productInfoText.gameObject : null);
        CollapseInactiveLayout(productListContainer != null ? productListContainer.gameObject : null);
        CollapseInactiveLayout(inventoryInfoText != null ? inventoryInfoText.gameObject : null);
        CollapseInactiveLayout(productionDiagramRoot);
        CollapseInactiveLayout(productionRateControlRoot);
        CollapseInactiveLayout(pickupInventoryRoot);
        CollapseInactiveLayout(stationSummaryRoot);

        if (stationTitleText != null)
        {
            stationTitleText.fontSize = 20;
            TightenLabel(stationTitleText, 28f);
        }

        if (statusText != null)
        {
            statusText.text = string.Empty;
            statusText.gameObject.SetActive(false);
        }

        if (productInfoText != null && productInfoText.gameObject.activeSelf)
            TightenLabel(productInfoText, 22f);

        if (productListContainer != null && productListContainer.gameObject.activeSelf)
        {
            var listLe = productListContainer.GetComponent<LayoutElement>();
            if (listLe == null) listLe = productListContainer.gameObject.AddComponent<LayoutElement>();
            // Recipe cards are 106 px tall. Do not collapse their container after
            // RefreshProductSection has sized it, or later siblings overlap them.
            listLe.minHeight = Mathf.Max(122f, listLe.minHeight);
            listLe.preferredHeight = Mathf.Max(122f, listLe.preferredHeight);
            listLe.flexibleHeight = 0;
        }

        if (inventoryInfoText != null && inventoryInfoText.gameObject.activeSelf)
        {
            var invLe = inventoryInfoText.GetComponent<LayoutElement>();
            if (invLe != null)
            {
                invLe.minHeight = 140;
                invLe.preferredHeight = 140;
                invLe.flexibleHeight = 0;
            }
        }

        // Keep a predictable vertical order regardless of the serialized scene hierarchy.
        if (stationTitleText != null) stationTitleText.transform.SetSiblingIndex(0);
        if (heatLampCompact)
        {
            if (pickupInventoryRoot != null) pickupInventoryRoot.transform.SetSiblingIndex(1);
            if (stationSummaryRoot != null) stationSummaryRoot.transform.SetSiblingIndex(2);
            if (statusText != null) statusText.transform.SetSiblingIndex(3);
        }
        else
        {
            if (productionDiagramRoot != null) productionDiagramRoot.transform.SetSiblingIndex(1);
            if (productionRateControlRoot != null) productionRateControlRoot.transform.SetSiblingIndex(2);
            if (productInfoText != null) productInfoText.transform.SetSiblingIndex(3);
            if (productListContainer != null && productListContainer.parent == stationPopup.transform)
                productListContainer.SetSiblingIndex(4);
            if (stationSummaryRoot != null) stationSummaryRoot.transform.SetSiblingIndex(5);
            if (statusText != null) statusText.transform.SetSiblingIndex(6);
        }

        AssemblyStation selectedAssembly = selectedStation != null
            ? selectedStation.GetComponent<AssemblyStation>() : null;
        bool hasThreeInputRecipe = selectedAssembly != null
            && selectedAssembly.GetSelectedRecipe()?.thirdInput != null;
        bool needsWideProductionDiagram = productionInputCard != null && productionInputCard.activeSelf;
        float width = registerCompact ? 320f
            : (hasRecipeControls || needsWideProductionDiagram ? 500f : 360f);
        if (!usingScenePopup)
            ApplyPopupLayout(rt, width, rt.sizeDelta.y);
        else
        {
            float currentWidth = rt.sizeDelta.x;
            float resolvedWidth = hasThreeInputRecipe
                ? Mathf.Max(500f, currentWidth)
                : (currentWidth >= 499f ? width : Mathf.Max(width, currentWidth));
            rt.sizeDelta = new Vector2(resolvedWidth, rt.sizeDelta.y);
        }

        // Resolve this popup's children after setting their final width. A
        // global canvas flush also rebuilds the large Business/Inventory lists.
        LayoutRebuilder.ForceRebuildLayoutImmediate(rt);

        float minimumHeight = registerCompact ? 142f : (heatLampCompact ? 246f : 310f);
        float preferredHeight = LayoutUtility.GetPreferredHeight(rt);
        float height = Mathf.Max(minimumHeight, preferredHeight);
        rt.sizeDelta = new Vector2(rt.sizeDelta.x, height);

        // Keep the complete station panel in view at shorter resolutions while
        // preserving its layout proportions and centered vertical position.
        RectTransform canvasRect = rt.parent as RectTransform;
        float availableHeight = canvasRect != null
            ? Mathf.Max(1f, canvasRect.rect.height - 24f)
            : Mathf.Max(1f, Screen.height - 24f);
        float scale = height > availableHeight ? availableHeight / height : 1f;
        rt.localScale = Vector3.one * scale;
        CenterPopupVertically(rt);
        LayoutRebuilder.MarkLayoutForRebuild(rt);
    }

    void CenterPopupVertically(RectTransform rt)
    {
        if (rt == null) return;
        Vector2 min = rt.anchorMin;
        Vector2 max = rt.anchorMax;
        min.y = 0.5f;
        max.y = 0.5f;
        rt.anchorMin = min;
        rt.anchorMax = max;

        Vector2 pivot = rt.pivot;
        pivot.y = 0.5f;
        rt.pivot = pivot;

        Vector2 position = rt.anchoredPosition;
        position.y = popupAnchoredPosition.y;
        rt.anchoredPosition = position;
    }

    static void CollapseInactiveLayout(GameObject go)
    {
        if (go == null || go.activeSelf) return;
        var le = go.GetComponent<LayoutElement>();
        if (le == null) return;
        le.minHeight = 0;
        le.preferredHeight = 0;
        le.flexibleHeight = 0;
    }

    void RefreshHeatLampInventory()
    {
        EnsureInventoryUI();
        if (pickupInventoryRoot == null) return;

        var lamp = selectedStation != null ? selectedStation.GetComponent<HeatLampStation>() : null;
        bool show = lamp != null;
        pickupInventoryRoot.SetActive(show);
        if (inventoryInfoText != null) inventoryInfoText.gameObject.SetActive(false);
        if (!show) return;

        var inventorySize = pickupInventoryRoot.GetComponent<LayoutElement>();
        bool showSecondRow = lamp.maxCapacity > 4;
        if (inventorySize != null)
        {
            inventorySize.minHeight = showSecondRow ? 272f : 170f;
            inventorySize.preferredHeight = inventorySize.minHeight;
            inventorySize.flexibleHeight = 0f;
        }
        if (pickupSecondRow != null)
            pickupSecondRow.SetActive(showSecondRow);

        pickupStockText.text = "STOCK  " + lamp.Count + " / " + lamp.maxCapacity;
        if (pickupDiscardAllButton != null)
        {
            pickupDiscardAllButton.interactable = lamp.Count > 0;
            if (pickupDiscardAllLabel != null)
                pickupDiscardAllLabel.text = lamp.Count > 0
                    ? "THROW OUT ALL (" + lamp.Count + ")" : "NOTHING TO THROW OUT";
        }
        for (int i = 0; i < pickupSlotPreviews.Length; i++)
        {
            HeldMeal meal = i < lamp.Meals.Count ? lamp.Meals[i] : null;
            ItemDefinition item = meal != null && meal.order != null ? meal.order.PrimaryItem : null;
            GameObject prefab = GetPickupPreviewPrefab(item);
            string label = item != null ? DisplayItemName(item) : "Empty";
            SetDiagramPreview(pickupSlotPreviews[i], prefab, label);
            pickupSlotLabels[i].text = label;
            pickupSlotLabels[i].color = item != null
                ? GameUITheme.TextPrimary : GameUITheme.TextSecondary;

            TextMeshProUGUI expiryLabel = pickupSlotExpiryLabels[i];
            if (expiryLabel != null)
            {
                bool occupied = item != null && meal != null;
                expiryLabel.gameObject.SetActive(occupied);
                if (occupied)
                {
                    int secondsLeft = Mathf.CeilToInt(lamp.GetRemainingSeconds(meal));
                    expiryLabel.text = $"{secondsLeft}s left";
                    expiryLabel.color = secondsLeft <= 15
                        ? GameUITheme.DangerAccent : GameUITheme.Accent;
                }
            }
        }
    }

    void EnsureInventoryUI()
    {
        if (stationPopup == null) return;
        if (inventoryInfoText == null)
        {

        inventoryInfoText = CreateLabel(stationPopup.transform, "Inventory\n—", 18);
        inventoryInfoText.gameObject.name = "InventoryInfo";
        inventoryInfoText.alignment = TextAlignmentOptions.Center;
        inventoryInfoText.color = GameUITheme.Accent;
        var le = inventoryInfoText.GetComponent<LayoutElement>();
        le.minHeight = 90;
        le.flexibleHeight = 1;
        inventoryInfoText.gameObject.SetActive(false);
        }

        if (pickupInventoryRoot != null) return;
        pickupInventoryRoot = new GameObject("PickupInventory", typeof(RectTransform),
            typeof(VerticalLayoutGroup), typeof(LayoutElement));
        pickupInventoryRoot.transform.SetParent(stationPopup.transform, false);
        var rootLayout = pickupInventoryRoot.GetComponent<VerticalLayoutGroup>();
        rootLayout.spacing = 4f;
        rootLayout.childAlignment = TextAnchor.UpperCenter;
        rootLayout.childControlWidth = true;
        rootLayout.childControlHeight = true;
        rootLayout.childForceExpandWidth = true;
        rootLayout.childForceExpandHeight = false;
        var rootSize = pickupInventoryRoot.GetComponent<LayoutElement>();
        rootSize.minHeight = 170f;
        rootSize.preferredHeight = 170f;
        rootSize.flexibleHeight = 0f;

        pickupStockText = CreateDiagramText(pickupInventoryRoot.transform, "Stock", "STOCK  0 / 4", 14f, 22f);
        pickupStockText.fontStyle = FontStyles.Bold;
        pickupStockText.color = GameUITheme.Accent;

        for (int rowIndex = 0; rowIndex < 2; rowIndex++)
        {
            var row = new GameObject("Slots" + (rowIndex + 1), typeof(RectTransform),
                typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            row.transform.SetParent(pickupInventoryRoot.transform, false);
            var rowLayout = row.GetComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 5f;
            rowLayout.childAlignment = TextAnchor.MiddleCenter;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = true;
            var rowSize = row.GetComponent<LayoutElement>();
            rowSize.minHeight = 98f;
            rowSize.preferredHeight = 98f;
            rowSize.flexibleHeight = 0f;

            for (int i = rowIndex * 4; i < (rowIndex + 1) * 4; i++)
                CreatePickupInventorySlot(row.transform, i);
            if (rowIndex == 1)
            {
                pickupSecondRow = row;
                row.SetActive(false);
            }
        }

        pickupDiscardAllButton = CreateButton(pickupInventoryRoot.transform, "THROW OUT ALL", ThrowOutPickupStock);
        pickupDiscardAllButton.gameObject.name = "ThrowOutAllButton";
        pickupDiscardAllButton.GetComponent<Image>().color = GameUITheme.Danger;
        LayoutElement discardSize = pickupDiscardAllButton.GetComponent<LayoutElement>();
        discardSize.minHeight = 34f;
        discardSize.preferredHeight = 34f;
        pickupDiscardAllLabel = pickupDiscardAllButton.transform.Find("Text")?.GetComponent<TextMeshProUGUI>();

        pickupInventoryRoot.SetActive(false);
    }

    void ThrowOutPickupStock()
    {
        HeatLampStation lamp = selectedStation != null
            ? selectedStation.GetComponent<HeatLampStation>() : null;
        if (lamp == null || lamp.Count <= 0) return;

        lamp.ClearAllMeals();
        RefreshHeatLampInventory();
        ApplyPanelLayout(true);
    }

    void CreatePickupInventorySlot(Transform parent, int index)
    {
        var slot = new GameObject("Slot" + (index + 1), typeof(RectTransform), typeof(Image),
            typeof(VerticalLayoutGroup), typeof(LayoutElement));
        slot.transform.SetParent(parent, false);
        slot.GetComponent<Image>().color = GameUITheme.Surface;
        var slotLayout = slot.GetComponent<VerticalLayoutGroup>();
        slotLayout.padding = new RectOffset(3, 3, 3, 3);
        slotLayout.spacing = 2f;
        slotLayout.childAlignment = TextAnchor.UpperCenter;
        slotLayout.childControlWidth = true;
        slotLayout.childControlHeight = true;
        slotLayout.childForceExpandWidth = true;
        slotLayout.childForceExpandHeight = false;
        var slotSize = slot.GetComponent<LayoutElement>();
        slotSize.minWidth = 54f;
        slotSize.preferredWidth = 60f;
        slotSize.flexibleWidth = 1f;

        var previewFrame = new GameObject("PreviewFrame", typeof(RectTransform), typeof(Image),
            typeof(LayoutElement));
        previewFrame.transform.SetParent(slot.transform, false);
        previewFrame.GetComponent<Image>().color = GameUITheme.Charcoal;
        var frameSize = previewFrame.GetComponent<LayoutElement>();
        frameSize.minHeight = 52f;
        frameSize.preferredHeight = 52f;

        var previewObject = new GameObject("Preview", typeof(RectTransform), typeof(RawImage),
            typeof(AspectRatioFitter));
        previewObject.transform.SetParent(previewFrame.transform, false);
        var preview = previewObject.GetComponent<RawImage>();
        preview.raycastTarget = false;
        var fitter = previewObject.GetComponent<AspectRatioFitter>();
        fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        fitter.aspectRatio = 1f;
        pickupSlotPreviews[index] = preview;

        var label = CreateDiagramText(slot.transform, "Item", "Empty", 9f, 18f);
        label.enableAutoSizing = true;
        label.fontSizeMin = 7f;
        label.fontSizeMax = 9f;
        pickupSlotLabels[index] = label;

        var expiry = CreateDiagramText(slot.transform, "Expiry", "60s left", 9f, 14f);
        expiry.fontStyle = FontStyles.Bold;
        expiry.color = GameUITheme.Accent;
        expiry.gameObject.SetActive(false);
        pickupSlotExpiryLabels[index] = expiry;
    }

    GameObject GetPickupPreviewPrefab(ItemDefinition item)
    {
        if (item == null) return null;
        if (item.prefab != null) return item.prefab;
        CustomerOrderConfig menu = ProductionManager.Instance != null
            ? ProductionManager.Instance.orderConfig : null;
        if (menu != null)
        {
            if (menu.IsBurger(item)) return burgerPreviewPrefab;
            if (menu.IsFries(item)) return cookedFriesPreviewPrefab;
            if (menu.IsDrink(item)) return drinkPreviewPrefab;
        }
        return null;
    }

    static IEnumerable<ItemDefinition> GetCuttingOutputs(CustomerOrderConfig config)
    {
        if (config == null) yield break;
        foreach (CuttingRecipeDefinition recipe in config.GetCuttingRecipes())
            if (recipe != null && recipe.output != null)
                yield return recipe.output;
    }

    void RefreshProductSection()
    {
        EnsureProductUI();
        if (productInfoText == null || productListContainer == null) return;

        var grill = selectedStation != null ? selectedStation.GetComponent<GrillStation>() : null;
        var assembly = selectedStation != null ? selectedStation.GetComponent<AssemblyStation>() : null;
        var freezer = selectedStation != null ? selectedStation.GetComponent<FreezerStation>() : null;
        var pantry = selectedStation != null ? selectedStation.GetComponent<PantryStation>() : null;
        var cutting = selectedStation != null ? selectedStation.GetComponent<CuttingStation>() : null;
        var fryer = selectedStation != null ? selectedStation.GetComponent<FryerStation>() : null;
        bool show = grill != null || assembly != null || freezer != null || pantry != null
            || cutting != null || fryer != null;

        productInfoText.gameObject.SetActive(show);
        productListContainer.gameObject.SetActive(show);
        if (!show)
        {
            productBuildHash = int.MinValue;
            return;
        }

        ConfigureProductListLayout();

        ItemDefinition current = grill != null ? grill.GetSelectedOutput()
            : assembly != null ? assembly.selectedProduct
            : freezer != null ? freezer.selectedItem
            : pantry != null ? pantry.selectedItem
            : cutting != null ? cutting.selectedProduct
            : fryer != null ? fryer.GetSelectedOutput() : null;

        int currentProductHash = GetProductBuildHash(current, assembly);
        if (currentProductHash == productBuildHash && productListContainer.childCount > 0)
        {
            LayoutElement cachedListSize = productListContainer.GetComponent<LayoutElement>();
            if (cachedListSize != null)
            {
                float cachedHeight = Mathf.Max(122f, productListContainer.childCount * 117f
                    + Mathf.Max(0, productListContainer.childCount - 1) * 5f);
                cachedListSize.minHeight = cachedHeight;
                cachedListSize.preferredHeight = cachedHeight;
            }
            return;
        }

        // Destroy is deferred until the end of the frame. Disable outgoing cards
        // first so the layout system never measures old and new recipe rows together.
        for (int i = productListContainer.childCount - 1; i >= 0; i--)
        {
            GameObject oldRow = productListContainer.GetChild(i).gameObject;
            oldRow.SetActive(false);
            Destroy(oldRow);
        }

        var pm = ProductionManager.Instance;
        var config = pm != null ? pm.orderConfig : null;
        if (config == null)
        {
            productListContainer.gameObject.SetActive(false);
            productBuildHash = int.MinValue;
            return;
        }

        productBuildHash = currentProductHash;

        productInfoText.text = freezer != null || pantry != null
            ? "SELECT STORED INGREDIENT" : "SELECT RECIPE";
        if (pantry != null)
            productInfoText.text = "SELECT ONE INGREDIENT · CLICK SELECTED TO CLEAR";
        productInfoText.fontSize = 12f;
        productInfoText.fontStyle = FontStyles.Bold;
        productInfoText.alignment = TextAlignmentOptions.Center;
        productInfoText.color = new Color(0.78f, 0.82f, 0.88f, 1f);

        if (assembly != null)
        {
            Transform recipeRow = null;
            int recipeCount = 0;
            int recipeRows = 0;
            int columnsPerRow = GetRecipeColumnsPerRow();
            AssemblyRecipeDefinition currentRecipe = assembly.GetSelectedRecipe();
            bool shakeStation = assembly.GetComponent<ShakeStation>() != null;
            productInfoText.text = assembly.IsMk2
                ? "SELECT MK2 RECIPE"
                : "SELECT 2-INPUT MK1 RECIPE";
            foreach (AssemblyRecipeDefinition recipe in config.GetAssemblyRecipes())
            {
                if (recipe == null) continue;
                if (recipe.RequiresMk2 && !assembly.IsMk2) continue;
                bool shakeRecipe = config.IsDrink(recipe.output);
                if (shakeStation != shakeRecipe) continue;
                if (recipeCount % columnsPerRow == 0)
                {
                    recipeRow = CreateRecipeRow();
                    recipeRows++;
                }
                recipeCount++;
                bool selectedRecipe = currentRecipe == recipe;
                Button recipeButton = CreateRecipeCard(recipeRow, recipe, selectedRecipe);
                AssemblyRecipeDefinition capturedRecipe = recipe;
                recipeButton.onClick.AddListener(() => ChooseAssemblyRecipe(capturedRecipe));
            }

            LayoutElement listSize = productListContainer.GetComponent<LayoutElement>();
            if (listSize != null)
            {
                float height = Mathf.Max(122f,
                    recipeRows * 117f + Mathf.Max(0, recipeRows - 1) * 5f);
                listSize.minHeight = height;
                listSize.preferredHeight = height;
            }
            if (recipeCount == 0)
            {
                productInfoText.text = assembly.IsMk2
                    ? "MK2: no 3-input recipes unlocked yet"
                    : "MK1: no 2-input recipes available";
            }
            productListContainer.gameObject.SetActive(recipeCount > 0);
            return;
        }

        IEnumerable<ItemDefinition> options = freezer != null
            ? config.GetFreezerIngredients()
            : pantry != null ? config.GetPantryIngredients()
            : cutting != null ? GetCuttingOutputs(config)
            : fryer != null ? config.GetFryerProducts()
            : config.GetGrillProducts();
        Transform optionRow = null;
        int optionCount = 0;
        int rowCount = 0;
        int optionColumnsPerRow = GetRecipeColumnsPerRow();
        foreach (var item in options)
        {
            if (item == null) continue;
            if ((freezer != null || pantry != null) && config.IsDrink(item)) continue;
            if (optionCount % optionColumnsPerRow == 0)
            {
                optionRow = CreateRecipeRow();
                rowCount++;
            }
            optionCount++;
            bool selected = pantry != null ? pantry.CanDispense(item) : current == item;
            Button btn = CreateRecipeCard(optionRow, item, selected);
            var captured = item;
            btn.onClick.AddListener(() => ChooseStationProduct(captured));
        }

        LayoutElement grillListSize = productListContainer.GetComponent<LayoutElement>();
        if (grillListSize != null)
        {
            float height = Mathf.Max(122f, rowCount * 117f + Mathf.Max(0, rowCount - 1) * 5f);
            grillListSize.minHeight = height;
            grillListSize.preferredHeight = height;
        }
        productListContainer.gameObject.SetActive(optionCount > 0);
    }

    void OpenRecipePicker()
    {
        if (IsShiftConfigurationLocked) return;
        if (selectedStation == null) return;
        EnsureRecipePickerUI();
        if (recipePickerRoot == null || recipePickerContent == null) return;

        // Rebuild the options for the picker width so its full space is used
        // efficiently instead of retaining the compact three-column card grid.
        recipePickerOpen = true;
        productBuildHash = int.MinValue;
        EnsureProductUI();
        RefreshProductSection();
        if (productListContainer == null || productListContainer.childCount == 0)
        {
            recipePickerOpen = false;
            if (productionOutputSelectButton != null)
                productionOutputSelectButton.interactable = false;
            return;
        }
        productListContainer.gameObject.SetActive(true);
        productListContainer.SetParent(recipePickerContent, false);
        productListContainer.SetAsLastSibling();
        LayoutElement listSize = productListContainer.GetComponent<LayoutElement>();
        RectTransform pickerPanelRect = recipePickerRoot.transform.Find("Panel") as RectTransform;
        if (listSize != null && pickerPanelRect != null)
        {
            RectTransform pickerCanvasRect = recipePickerRoot.transform.parent as RectTransform;
            float canvasHeight = pickerCanvasRect != null ? pickerCanvasRect.rect.height : Screen.height;
            float maxHeight = Mathf.Max(320f, Mathf.Min(720f, canvasHeight - 48f));
            float desiredHeight = listSize.preferredHeight + 94f;
            pickerPanelRect.sizeDelta = new Vector2(pickerPanelRect.sizeDelta.x,
                Mathf.Clamp(desiredHeight, 320f, maxHeight));
        }
        recipePickerRoot.SetActive(true);
        recipePickerRoot.transform.SetAsLastSibling();
        if (productionOutputSelectButton != null)
            productionOutputSelectButton.interactable = false;
        LayoutRebuilder.MarkLayoutForRebuild(recipePickerRoot.transform as RectTransform);
        Sfx.Play(SfxId.UiOpen);
    }

    void ChooseStationProduct(ItemDefinition item)
    {
        SetSelectedProduct(item);
        CloseRecipePicker();
    }

    void ChooseAssemblyRecipe(AssemblyRecipeDefinition recipe)
    {
        SetSelectedAssemblyRecipe(recipe);
        CloseRecipePicker();
    }

    void CloseRecipePicker()
    {
        if (!recipePickerOpen && (productListContainer == null || stationPopup == null
            || productListContainer.parent == stationPopup.transform))
            return;

        recipePickerOpen = false;
        if (recipePickerRoot != null)
            recipePickerRoot.SetActive(false);
        if (productListContainer != null && stationPopup != null)
        {
            productListContainer.SetParent(stationPopup.transform, false);
            productListContainer.SetSiblingIndex(4);
            productListContainer.gameObject.SetActive(false);
            productBuildHash = int.MinValue;
        }
        if (productInfoText != null && productInfoText.gameObject.activeSelf)
            productInfoText.text = GetItemPickerHint();

        if (selectedStation != null && stationPopup != null && stationPopup.activeSelf)
            ApplyPanelLayout(selectedStation.GetComponent<HeatLampStation>() != null);
        if (productionOutputSelectButton != null && productListContainer != null)
            productionOutputSelectButton.interactable = productListContainer.childCount > 0;
    }

    string GetItemPickerHint() => selectedStation != null
        && (selectedStation.GetComponent<PantryStation>() != null
            || selectedStation.GetComponent<FreezerStation>() != null)
        ? "CLICK TO CHOOSE INGREDIENT" : "CLICK OUTPUT TO CHANGE";

    void EnsureRecipePickerUI()
    {
        if (recipePickerRoot != null) return;
        Canvas canvas = ResolvePlayerUICanvas();
        if (canvas == null) return;

        recipePickerRoot = new GameObject("StationRecipePicker", typeof(RectTransform), typeof(Image));
        recipePickerRoot.transform.SetParent(canvas.transform, false);
        RectTransform overlayRect = (RectTransform)recipePickerRoot.transform;
        overlayRect.anchorMin = Vector2.zero;
        overlayRect.anchorMax = Vector2.one;
        overlayRect.offsetMin = Vector2.zero;
        overlayRect.offsetMax = Vector2.zero;
        Image overlayImage = recipePickerRoot.GetComponent<Image>();
        overlayImage.color = new Color(0f, 0f, 0f, 0.72f);
        overlayImage.raycastTarget = true;

        GameObject panel = new GameObject("Panel", typeof(RectTransform), typeof(Image),
            typeof(VerticalLayoutGroup));
        panel.transform.SetParent(recipePickerRoot.transform, false);
        RectTransform panelRect = (RectTransform)panel.transform;
        panelRect.anchorMin = new Vector2(0.5f, 0.5f);
        panelRect.anchorMax = new Vector2(0.5f, 0.5f);
        panelRect.pivot = new Vector2(0.5f, 0.5f);
        RectTransform canvasRect = canvas.transform as RectTransform;
        float canvasHeight = canvasRect != null ? canvasRect.rect.height : Screen.height;
        float canvasWidth = canvasRect != null ? canvasRect.rect.width : Screen.width;
        float panelHeight = Mathf.Clamp(canvasHeight - 48f, 360f, 720f);
        float panelWidth = Mathf.Clamp(canvasWidth - 48f, 320f, 700f);
        panelRect.sizeDelta = new Vector2(panelWidth, panelHeight);
        Image panelImage = panel.GetComponent<Image>();
        panelImage.color = GameUITheme.Panel;
        panelImage.raycastTarget = true;

        VerticalLayoutGroup panelLayout = panel.GetComponent<VerticalLayoutGroup>();
        panelLayout.padding = new RectOffset(14, 14, 12, 12);
        panelLayout.spacing = 8f;
        panelLayout.childAlignment = TextAnchor.UpperCenter;
        panelLayout.childControlWidth = true;
        panelLayout.childControlHeight = true;
        panelLayout.childForceExpandWidth = true;
        panelLayout.childForceExpandHeight = false;

        GameObject header = new GameObject("Header", typeof(RectTransform),
            typeof(HorizontalLayoutGroup), typeof(LayoutElement));
        header.transform.SetParent(panel.transform, false);
        LayoutElement headerSize = header.GetComponent<LayoutElement>();
        headerSize.minHeight = 42f;
        headerSize.preferredHeight = 42f;
        headerSize.flexibleHeight = 0f;
        HorizontalLayoutGroup headerLayout = header.GetComponent<HorizontalLayoutGroup>();
        headerLayout.spacing = 8f;
        headerLayout.childAlignment = TextAnchor.MiddleCenter;
        headerLayout.childControlWidth = true;
        headerLayout.childControlHeight = true;
        headerLayout.childForceExpandWidth = false;
        headerLayout.childForceExpandHeight = true;

        TextMeshProUGUI heading = CreateDiagramText(header.transform, "Title",
            "SELECT RECIPE OR OUTPUT", 20f, 34f);
        heading.alignment = TextAlignmentOptions.MidlineLeft;
        heading.fontStyle = FontStyles.Bold;
        LayoutElement headingSize = heading.GetComponent<LayoutElement>();
        headingSize.flexibleWidth = 1f;

        Button closeButton = CreateButton(header.transform, "Close", CloseRecipePicker);
        closeButton.GetComponentInChildren<TextMeshProUGUI>(true).text = "CLOSE";
        LayoutElement closeSize = closeButton.GetComponent<LayoutElement>();
        closeSize.minWidth = 90f;
        closeSize.preferredWidth = 90f;
        closeSize.minHeight = 42f;
        closeSize.preferredHeight = 42f;
        closeSize.flexibleHeight = 0f;

        GameObject scrollObject = new GameObject("RecipeScroll", typeof(RectTransform),
            typeof(Image), typeof(Mask), typeof(ScrollRect), typeof(LayoutElement));
        scrollObject.transform.SetParent(panel.transform, false);
        scrollObject.GetComponent<Image>().color = GameUITheme.Charcoal;
        scrollObject.GetComponent<Image>().raycastTarget = true;
        scrollObject.GetComponent<Mask>().showMaskGraphic = true;
        LayoutElement scrollSize = scrollObject.GetComponent<LayoutElement>();
        scrollSize.minHeight = 240f;
        scrollSize.flexibleHeight = 1f;

        GameObject content = new GameObject("Content", typeof(RectTransform),
            typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
        content.transform.SetParent(scrollObject.transform, false);
        RectTransform contentRect = (RectTransform)content.transform;
        contentRect.anchorMin = new Vector2(0f, 1f);
        contentRect.anchorMax = new Vector2(1f, 1f);
        contentRect.pivot = new Vector2(0.5f, 1f);
        contentRect.offsetMin = Vector2.zero;
        contentRect.offsetMax = Vector2.zero;
        VerticalLayoutGroup contentLayout = content.GetComponent<VerticalLayoutGroup>();
        contentLayout.padding = new RectOffset(10, 10, 10, 10);
        contentLayout.spacing = 8f;
        contentLayout.childAlignment = TextAnchor.UpperCenter;
        contentLayout.childControlWidth = true;
        contentLayout.childControlHeight = true;
        contentLayout.childForceExpandWidth = true;
        contentLayout.childForceExpandHeight = false;
        ContentSizeFitter contentFitter = content.GetComponent<ContentSizeFitter>();
        contentFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
        contentFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        ScrollRect scroll = scrollObject.GetComponent<ScrollRect>();
        scroll.content = contentRect;
        scroll.viewport = (RectTransform)scrollObject.transform;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 30f;
        recipePickerContent = content.transform;
        recipePickerRoot.SetActive(false);
    }

    int GetRecipeColumnsPerRow()
    {
        if (!recipePickerOpen || recipePickerRoot == null) return 3;
        RectTransform panelRect = recipePickerRoot.transform.Find("Panel") as RectTransform;
        float width = panelRect != null ? panelRect.sizeDelta.x : 700f;
        return Mathf.Clamp(Mathf.FloorToInt((width - 48f) / 116f), 1, 6);
    }

    int GetProductBuildHash(ItemDefinition current, AssemblyStation assembly)
    {
        unchecked
        {
            int hash = 17;
            hash = hash * 31 + (selectedStation != null ? selectedStation.GetInstanceID() : 0);
            hash = hash * 31 + (assembly != null && assembly.IsMk2 ? 1 : 0);
            hash = hash * 31 + (current != null ? current.GetInstanceID() : 0);
            hash = hash * 31 + MilestoneFeatures.HighestReachedNumberedStage();
            AssemblyRecipeDefinition recipe = assembly != null ? assembly.GetSelectedRecipe() : null;
            hash = hash * 31 + (recipe != null && recipe.recipeName != null
                ? recipe.recipeName.GetHashCode() : 0);
            return hash;
        }
    }

    void ConfigureProductListLayout()
    {
        if (productListContainer == null) return;

        var vertical = productListContainer.GetComponent<VerticalLayoutGroup>();
        if (vertical == null)
            vertical = productListContainer.gameObject.AddComponent<VerticalLayoutGroup>();
        vertical.enabled = true;
        vertical.spacing = 5f;
        vertical.childAlignment = TextAnchor.MiddleCenter;
        vertical.childControlWidth = true;
        vertical.childControlHeight = true;
        vertical.childForceExpandWidth = true;
        vertical.childForceExpandHeight = false;
    }

    Transform CreateRecipeRow()
    {
        var row = new GameObject("RecipeCards", typeof(RectTransform), typeof(HorizontalLayoutGroup),
            typeof(LayoutElement));
        row.transform.SetParent(productListContainer, false);

        var layout = row.GetComponent<HorizontalLayoutGroup>();
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;

        var size = row.GetComponent<LayoutElement>();
        size.minHeight = 112f;
        size.preferredHeight = 112f;
        size.flexibleHeight = 0f;
        return row.transform;
    }

    Button CreateRecipeCard(Transform parent, AssemblyRecipeDefinition recipe, bool selected)
    {
        GameObject previewPrefab = recipe.output != null ? recipe.output.prefab : null;
        if (previewPrefab == null)
            previewPrefab = GetPickupPreviewPrefab(recipe.output);
        return CreateRecipeCardVisual(parent, recipe.DisplayName, previewPrefab, selected);
    }

    Button CreateRecipeCard(Transform parent, ItemDefinition product, bool selected)
    {
        string recipeName = DisplayItemName(product);
        GameObject previewPrefab = product != null ? product.prefab : null;
        if (previewPrefab == null)
            previewPrefab = GetPickupPreviewPrefab(product);
        return CreateRecipeCardVisual(parent, recipeName, previewPrefab, selected);
    }

    Button CreateRecipeCardVisual(Transform parent, string recipeDisplayName, GameObject previewPrefab, bool selected)
    {
        var card = new GameObject("Recipe_" + recipeDisplayName, typeof(RectTransform), typeof(Image),
            typeof(Button), typeof(VerticalLayoutGroup), typeof(LayoutElement), typeof(Outline));
        card.transform.SetParent(parent, false);

        var background = card.GetComponent<Image>();
        background.color = selected
            ? new Color(0.24f, 0.43f, 0.34f, 1f)
            : new Color(0.075f, 0.085f, 0.115f, 0.98f);

        var outline = card.GetComponent<Outline>();
        outline.effectColor = selected
            ? new Color(0.50f, 0.72f, 0.62f, 1f)
            : new Color(0.18f, 0.21f, 0.25f, 1f);
        outline.effectDistance = new Vector2(2f, -2f);

        var button = card.GetComponent<Button>();
        button.targetGraphic = background;
        var colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.08f, 1.08f, 1.08f, 1f);
        colors.pressedColor = new Color(0.86f, 0.9f, 0.88f, 1f);
        colors.selectedColor = Color.white;
        colors.colorMultiplier = 1f;
        button.colors = colors;

        var cardLayout = card.GetComponent<VerticalLayoutGroup>();
        cardLayout.padding = new RectOffset(6, 6, 6, 5);
        cardLayout.spacing = 4f;
        cardLayout.childAlignment = TextAnchor.UpperCenter;
        cardLayout.childControlWidth = true;
        cardLayout.childControlHeight = true;
        cardLayout.childForceExpandWidth = true;
        cardLayout.childForceExpandHeight = false;

        var cardSize = card.GetComponent<LayoutElement>();
        cardSize.minWidth = 96f;
        cardSize.preferredWidth = 108f;
        cardSize.flexibleWidth = 0f;
        cardSize.minHeight = 106f;
        cardSize.preferredHeight = 106f;

        var previewFrame = new GameObject("PreviewFrame", typeof(RectTransform), typeof(Image),
            typeof(LayoutElement));
        previewFrame.transform.SetParent(card.transform, false);
        previewFrame.GetComponent<Image>().color = ItemPreviewThumbnails.BackgroundColor;
        var previewSize = previewFrame.GetComponent<LayoutElement>();
        previewSize.minHeight = 70f;
        previewSize.preferredHeight = 70f;
        previewSize.flexibleHeight = 0f;

        var previewObject = new GameObject("Preview", typeof(RectTransform), typeof(RawImage),
            typeof(AspectRatioFitter));
        previewObject.transform.SetParent(previewFrame.transform, false);
        var preview = previewObject.GetComponent<RawImage>();
        preview.raycastTarget = false;
        var previewFitter = previewObject.GetComponent<AspectRatioFitter>();
        previewFitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        previewFitter.aspectRatio = 1f;

        SetDiagramPreview(preview, previewPrefab, recipeDisplayName);

        TextMeshProUGUI recipeName = CreateDiagramText(card.transform, "RecipeName", recipeDisplayName, 12f, 20f);
        recipeName.fontStyle = FontStyles.Bold;
        recipeName.enableAutoSizing = true;
        recipeName.fontSizeMin = 9f;
        recipeName.fontSizeMax = 12f;
        return button;
    }

    void SetSelectedProduct(ItemDefinition item)
    {
        if (IsShiftConfigurationLocked) return;
        if (selectedStation == null || item == null) return;
        var grill = selectedStation.GetComponent<GrillStation>();
        if (grill != null)
        {
            grill.SetRecipeOutput(item);
            RevalidateSelectedStationOutput();
            WorkerAssignmentLinkVisuals.NotifyLinksChanged();
            RefreshPopup();
            SetStatus("Grill recipe set to " + DisplayItemName(item));
            return;
        }
        var freezer = selectedStation.GetComponent<FreezerStation>();
        if (freezer != null)
        {
            freezer.SetStoredItem(item);
            RevalidateSelectedStationOutput();
            WorkerAssignmentLinkVisuals.NotifyLinksChanged();
            RefreshPopup();
            SetStatus("Freezer set to store " + DisplayItemName(item));
            return;
        }
        var pantry = selectedStation.GetComponent<PantryStation>();
        if (pantry != null)
        {
            if (!pantry.ToggleStoredItem(item))
            {
                SetStatus("Pantry cannot dispense that ingredient.");
                return;
            }
            RevalidateSelectedStationOutput();
            WorkerAssignmentLinkVisuals.NotifyLinksChanged();
            RefreshPopup();
            SetStatus("Pantry: " + pantry.StoredItemsLabel);
            return;
        }
        var cutting = selectedStation.GetComponent<CuttingStation>();
        if (cutting != null)
        {
            var manager = ProductionManager.Instance;
            var config = manager != null ? manager.orderConfig : null;
            cutting.SetRecipe(config != null ? config.GetCuttingRecipe(item) : null);
            RevalidateSelectedStationOutput();
            WorkerAssignmentLinkVisuals.NotifyLinksChanged();
            RefreshPopup();
            SetStatus("Cutting recipe set to " + DisplayItemName(item));
            return;
        }
        var fryer = selectedStation.GetComponent<FryerStation>();
        if (fryer != null)
        {
            fryer.SetRecipeOutput(item);
            RevalidateSelectedStationOutput();
            WorkerAssignmentLinkVisuals.NotifyLinksChanged();
            RefreshPopup();
            SetStatus("Fryer recipe set to " + DisplayItemName(item));
            return;
        }
        var assembly = selectedStation.GetComponent<AssemblyStation>();
        if (assembly != null)
        {
            var manager = ProductionManager.Instance;
            var config = manager != null ? manager.orderConfig : null;
            AssemblyRecipeDefinition recipe = config != null ? config.GetAssemblyRecipe(item) : null;
            assembly.SetRecipe(recipe);
            if (recipe != null)
                TutorialVoiceEvents.Raise(TutorialVoiceEventId.RecipeConfigured(recipe.output));
            RevalidateSelectedStationOutput();
            WorkerAssignmentLinkVisuals.NotifyLinksChanged();
            RefreshAutomaticFlowNamesAfterRecipeChange();
            RefreshPopup();
            SetStatus("Assembly set to produce " + (item.itemName ?? item.name));
        }
    }

    void SetSelectedAssemblyRecipe(AssemblyRecipeDefinition recipe)
    {
        if (IsShiftConfigurationLocked) return;
        if (selectedStation == null || recipe == null) return;
        AssemblyStation assembly = selectedStation.GetComponent<AssemblyStation>();
        if (assembly == null) return;
        assembly.SetRecipe(recipe);
        TutorialVoiceEvents.Raise(TutorialVoiceEventId.RecipeConfigured(recipe.output));
        RevalidateSelectedStationOutput();
        WorkerAssignmentLinkVisuals.NotifyLinksChanged();
        RefreshAutomaticFlowNamesAfterRecipeChange();
        RefreshPopup();
        SetStatus("Assembly recipe set to " + recipe.DisplayName);
    }

    void RefreshAutomaticFlowNamesAfterRecipeChange()
    {
        ProductionManager production = ProductionManager.Instance;
        if (production != null)
            production.RefreshAutomaticProductionFlowNames();
        RefreshWorkersUi();
    }

    void EnsureProductUI()
    {
        if (stationPopup == null) return;
        if (productInfoText != null && productListContainer != null) return;

        productInfoText = CreateLabel(stationPopup.transform, "Produces: —", 14);
        productInfoText.gameObject.name = "ProductInfo";
        productInfoText.transform.SetSiblingIndex(3);

        var listGo = new GameObject("ProductList", typeof(RectTransform));
        listGo.transform.SetParent(stationPopup.transform, false);
        listGo.transform.SetSiblingIndex(4);
        productListContainer = listGo.transform;
        var listVlg = listGo.AddComponent<VerticalLayoutGroup>();
        listVlg.spacing = 4;
        listVlg.childForceExpandWidth = true;
        var le = listGo.AddComponent<LayoutElement>();
        le.minHeight = 40;
        le.flexibleHeight = 0;
    }

    Button CreateProductButton(string label, bool interactable)
    {
        var go = new GameObject("ProductPick", typeof(RectTransform));
        go.transform.SetParent(productListContainer, false);
        var img = go.AddComponent<Image>();
        img.color = interactable ? GameUITheme.Positive : GameUITheme.PanelSlate;
        var btn = go.AddComponent<Button>();
        btn.interactable = interactable;
        var btnLe = go.AddComponent<LayoutElement>();
        btnLe.minHeight = 32;
        btnLe.preferredHeight = 32;
        btnLe.flexibleHeight = 0;

        var textGo = new GameObject("Text", typeof(RectTransform));
        textGo.transform.SetParent(go.transform, false);
        var tmp = textGo.AddComponent<TextMeshProUGUI>();
        tmp.text = label;
        tmp.fontSize = 13;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = GameUITheme.TextPrimary;
        tmp.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        var tr = (RectTransform)textGo.transform;
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = Vector2.zero;
        tr.offsetMax = Vector2.zero;
        return btn;
    }

    void RebuildWorkerList(bool showPicker)
    {
        if (workerListContainer == null) return;

        for (int i = workerListContainer.childCount - 1; i >= 0; i--)
            Destroy(workerListContainer.GetChild(i).gameObject);

        if (!showPicker) return;

        var pm = ProductionManager.Instance;
        if (pm == null || pm.employees == null) return;

        foreach (var emp in pm.employees)
        {
            if (emp == null) continue;
            var btn = CreateListButton(
                emp.employeeName + " (" + emp.OperatedStationCount + " stations)", true);
            var captured = emp;
            btn.onClick.AddListener(() => AssignWorkerToSelected(captured));
        }
    }

    void AssignWorkerToSelected(KitchenEmployee emp)
    {
        if (IsShiftConfigurationLocked) return;
        if (selectedStation == null || emp == null) return;
        if (!selectedStation.IsWorkStation)
        {
            SetStatus("Only kitchen/register stations can have workers.");
            return;
        }

        selectedStation.SetWorker(emp);
        Sfx.Play(SfxId.AssignWorker);
        TutorialVoiceEvents.Raise(TutorialVoiceEventId.WorkerAssigned);
        WorkerAssignmentLinkVisuals.NotifyLinksChanged();
        pending = PendingAction.None;
        RefreshPopup();
        SetStatus(emp.employeeName + " assigned to " + selectedStation.DisplayName);
    }

    public void OnAssignWorkerClicked()
    {
        if (IsShiftConfigurationLocked) return;
        if (selectedStation == null) return;
        if (!selectedStation.IsWorkStation)
        {
            SetStatus("Only kitchen/register stations can be assigned a worker.");
            return;
        }
        pending = PendingAction.PickWorker;
        RebuildWorkerList(true);
        SetStatus("Pick a hired worker from the list.");
    }

    public void OnClearWorkerClicked()
    {
        if (selectedStation == null) return;
        selectedStation.ClearWorker();
        Sfx.Play(SfxId.ClearWorker);
        pending = PendingAction.None;
        RefreshPopup();
        SetStatus("Worker cleared.");
    }

    public void OnAssignOutputClicked()
    {
        pending = PendingAction.None;
        CancelOutputDrag();
        SetStatus("Station outputs are controlled by flows.");
    }

    public void OnClearOutputClicked()
    {
        if (selectedStation == null) return;
        selectedStation.ClearOutput();
        Sfx.Play(SfxId.ClearOutput);
        pending = PendingAction.None;
        RefreshPopup();
        SetStatus("Output cleared.");
    }

    void CancelAndHide()
    {
        CustomerWallDoor.HideActivePopup();
        pending = PendingAction.None;
        CancelOutputDrag();
        ClearEmployeeSelection();
        ClearSelection();
    }

    bool HasCancellableManageAction()
    {
        return outputDragActive
            || pending != PendingAction.None
            || selectedStation != null
            || selectedEmployee != null
            || CustomerWallDoor.HasActivePopup
            || (stationPopup != null && stationPopup.activeSelf);
    }

    void SetSelectedStation(StationNode node)
    {
        TutorialStationSelectionRevision++;
        if (selectedStation == node) return;

        expandedStationState = -1;
        if (stationStateExplanationText != null)
            stationStateExplanationText.gameObject.SetActive(false);
        LayoutElement summarySize = stationSummaryRoot != null
            ? stationSummaryRoot.GetComponent<LayoutElement>() : null;
        if (summarySize != null)
        {
            summarySize.minHeight = 36f;
            summarySize.preferredHeight = 36f;
        }
        // BuildPlacer owns the shared multi-selection while Kitchen is open.
        // Clearing its previous single-station highlight here would make
        // Ctrl/Shift-selected stations appear to lose their selection.
        if (!MainHudTabs.IsKitchenWorkspaceOpen)
            SetStationHighlighted(selectedStation, false);
        selectedStation = node;
        if (!MainHudTabs.IsKitchenWorkspaceOpen)
            SetStationHighlighted(selectedStation, true);
    }

    void ClearSelection()
    {
        ClearStationSelection();
    }

    void ClearStationSelection()
    {
        SetStationHighlighted(selectedStation, false);
        selectedStation = null;
        if (MainHudTabs.IsKitchenWorkspaceOpen)
            FindFirstObjectByType<BuildPlacer>(FindObjectsInactive.Include)
                ?.SelectStationForUnifiedWorkspace(null);
        selectedHighlight = null;
        HidePopup();
        if (IsCapturingFlow && capturedFlow != null)
            WorkerAssignmentLinkVisuals.SetFocusedFlow(capturedFlow);
        else if (selectedEmployee != null)
            WorkerAssignmentLinkVisuals.SetFocusedWorker(selectedEmployee);
        else
            WorkerAssignmentLinkVisuals.ClearFocus();
    }

    void SetStationHighlighted(StationNode node, bool on)
    {
        if (node == null) return;

        var highlight = StationSelectionHighlight.EnsureOn(node.gameObject);
        if (highlight == null) return;

        highlight.SetSelected(on);
        selectedHighlight = on ? highlight : null;
    }

    void HidePopup()
    {
        CloseRecipePicker();
        if (stationPopup != null && stationPopup.activeSelf)
        {
            stationPopup.SetActive(false);
            ShiftPlanningUI.SetStationPopupOpen(false);
        }
    }

    void EnsureWorkflowDecisionHud()
    {
        if (workflowDecisionHud != null && workflowDecisionText != null) return;
        if (playerUICanvas == null)
        {
            var named = GameObject.Find("PlayerUI");
            if (named != null) playerUICanvas = named.GetComponent<Canvas>();
            if (playerUICanvas == null) playerUICanvas = FindObjectOfType<Canvas>();
        }
        if (playerUICanvas == null) return;

        Transform existing = playerUICanvas.transform.Find("WorkflowDecisionHUD");
        if (existing != null)
        {
            workflowDecisionHud = existing.gameObject;
            workflowDecisionText = existing.Find("Text")?.GetComponent<TextMeshProUGUI>();
            return;
        }

        workflowDecisionHud = new GameObject("WorkflowDecisionHUD", typeof(RectTransform), typeof(Image));
        workflowDecisionHud.transform.SetParent(playerUICanvas.transform, false);
        var rect = (RectTransform)workflowDecisionHud.transform;
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = new Vector2(-24f, 24f);
        rect.sizeDelta = new Vector2(380f, 154f);
        var image = workflowDecisionHud.GetComponent<Image>();
        image.color = new Color(0.08f, 0.1f, 0.14f, 0.88f);
        image.raycastTarget = false;

        var titleObject = new GameObject("Title", typeof(RectTransform));
        titleObject.transform.SetParent(workflowDecisionHud.transform, false);
        var titleRect = (RectTransform)titleObject.transform;
        titleRect.anchorMin = new Vector2(0f, 1f);
        titleRect.anchorMax = new Vector2(1f, 1f);
        titleRect.pivot = new Vector2(0.5f, 1f);
        titleRect.anchoredPosition = new Vector2(0f, -8f);
        titleRect.sizeDelta = new Vector2(-24f, 32f);
        var title = titleObject.AddComponent<TextMeshProUGUI>();
        title.text = "Workflow";
        title.fontSize = 18f;
        title.fontStyle = FontStyles.Bold;
        title.color = Color.white;
        title.alignment = TextAlignmentOptions.MidlineLeft;
        title.raycastTarget = false;

        var headerObject = new GameObject("AnalysisHeader", typeof(RectTransform), typeof(Image));
        headerObject.transform.SetParent(workflowDecisionHud.transform, false);
        var headerRect = (RectTransform)headerObject.transform;
        headerRect.anchorMin = new Vector2(0f, 1f);
        headerRect.anchorMax = new Vector2(1f, 1f);
        headerRect.pivot = new Vector2(0.5f, 1f);
        headerRect.anchoredPosition = new Vector2(0f, -42f);
        headerRect.sizeDelta = new Vector2(-24f, 30f);
        var headerImage = headerObject.GetComponent<Image>();
        headerImage.color = new Color(0.28f, 0.36f, 0.48f, 1f);
        headerImage.raycastTarget = false;

        var labelObject = new GameObject("Label", typeof(RectTransform));
        labelObject.transform.SetParent(headerObject.transform, false);
        var labelRect = (RectTransform)labelObject.transform;
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(8f, 2f);
        labelRect.offsetMax = new Vector2(-8f, -2f);
        var label = labelObject.AddComponent<TextMeshProUGUI>();
        label.text = "Assignment Analysis";
        label.fontSize = 14f;
        label.color = Color.white;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;

        var textObject = new GameObject("Text", typeof(RectTransform));
        textObject.transform.SetParent(workflowDecisionHud.transform, false);
        var textRect = (RectTransform)textObject.transform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(12f, 10f);
        textRect.offsetMax = new Vector2(-12f, -78f);
        workflowDecisionText = textObject.AddComponent<TextMeshProUGUI>();
        workflowDecisionText.fontSize = 14f;
        workflowDecisionText.color = new Color(0.78f, 0.82f, 0.88f, 1f);
        workflowDecisionText.alignment = TextAlignmentOptions.TopLeft;
        workflowDecisionText.textWrappingMode = TextWrappingModes.Normal;
        workflowDecisionText.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) workflowDecisionText.font = TMP_Settings.defaultFontAsset;
        workflowDecisionHud.transform.SetAsLastSibling();
        workflowDecisionHud.SetActive(false);
    }

    public void BeginFlowCapture(ProductionFlowPlan flow, bool isNew = true)
    {
        if (flow == null) return;

        // The unified Kitchen workspace shares input with BuildPlacer. Clear
        // any pending placement or station move before flow capture takes over.
        BuildPlacer placer = FindFirstObjectByType<BuildPlacer>(FindObjectsInactive.Include);
        if (placer != null)
        {
            placer.CancelPlacement();
            placer.CancelDrag();
        }

        if (modeManager != null)
            modeManager.SetMode(GameModeManager.Mode.Manage);

        CancelOutputDrag();
        ClearEmployeeSelection();
        ClearSelection();
        HidePopup();

        capturingNewFlow = isNew;
        capturedFlow = flow;
        capturedFlow.kind = KitchenFlowKind.Custom;
        capturedOriginalOutputs.Clear();
        editBackupStations.Clear();
        editBackupStepIds.Clear();
        editBackupConnections.Clear();
        editBackupOutputs.Clear();
        activeFlowNode = null;

        if (isNew)
        {
            capturedFlow.stepIds.Clear();
            capturedFlow.stations.Clear();
            capturedFlow.connections.Clear();
            capturedFlow.graphInitialized = true;
        }
        else
        {
            // Rebuild GameObject route from saved steps if stations were lost (null refs, etc.).
            WorkerFlowAssigner.SynchronizeFlowRoute(capturedFlow);
            capturedFlow.EnsureLegacyConnections();

            // Snapshot so Esc can restore the previous route.
            if (capturedFlow.stations != null)
            {
                foreach (GameObject station in capturedFlow.stations)
                {
                    if (station == null) continue;
                    editBackupStations.Add(station);
                    StationNode node = StationNode.EnsureOn(station);
                    if (node != null)
                    {
                        editBackupOutputs[station] = node.outputTarget;
                        capturedOriginalOutputs[station] = node.outputTarget;
                    }
                }
            }
            if (capturedFlow.stepIds != null)
                editBackupStepIds.AddRange(capturedFlow.stepIds);
            foreach (ProductionFlowConnection connection in capturedFlow.connections)
                if (connection != null)
                    editBackupConnections.Add(new ProductionFlowConnection(connection.from, connection.to));
            if (capturedFlow.stations.Count > 0)
                activeFlowNode = StationNode.EnsureOn(capturedFlow.stations[capturedFlow.stations.Count - 1]);

            WorkerAssignmentLinkVisuals.SetFocusedFlow(capturedFlow);
        }

        var screen = FindObjectOfType<ManagementScreenController>();
        if (screen != null)
            screen.SuspendForWorldCapture();

        EnsureFlowCaptureHud();
        SetFlowCaptureHudVisible(true);
        RefreshFlowCaptureHud();
        WorkerAssignmentLinkVisuals.SetFocusedFlow(capturedFlow);
        if (isNew)
        {
            SetStatus("Drag from one station to the next to create the flow. Drag from the same station again to split it.");
        }
        else if (capturedFlow.stations.Count == 0)
        {
            SetStatus("Editing " + capturedFlow.flowName + ": drag between two stations to create the first path.");
        }
        else
        {
            SetStatus("Editing " + capturedFlow.flowName + ": drag station to station. Reuse a source node to create branches.");
        }
    }

    public void BeginFlowEdit(ProductionFlowPlan flow)
    {
        BeginFlowCapture(flow, isNew: false);
    }

    public bool FinishFlowCapture()
    {
        if (capturedFlow == null) return false;
        ProductionFlowPlan finished = capturedFlow;
        bool wasEdit = !capturingNewFlow;
        if (finished.stations.Count == 0 && !wasEdit)
        {
            SetStatus("A flow needs at least one station.");
            RefreshFlowCaptureHud();
            return false;
        }
        string routeProblem = finished.stations.Count > 0 ? ValidateFlowGraph(finished) : null;
        if (!string.IsNullOrEmpty(routeProblem))
        {
            SetStatus(routeProblem);
            RefreshFlowCaptureHud();
            return false;
        }

        capturedFlow = null;
        capturingNewFlow = false;
        capturedOriginalOutputs.Clear();
        editBackupStations.Clear();
        editBackupStepIds.Clear();
        editBackupConnections.Clear();
        editBackupOutputs.Clear();
        activeFlowNode = null;
        ClearFlowCaptureHighlights();
        SetFlowCaptureHudVisible(false);

        if (finished.stations.Count == 0)
        {
            foreach (KitchenEmployee worker in finished.workers)
                if (worker != null) worker.ClearAllOperatedStations();
            finished.workers.Clear();
        }
        WorkerFlowAssigner.SynchronizeFlowRoute(finished);
        OnboardingTutorial.NotifyFlowSaved(finished, wasEdit);

        ProductionManager production = ProductionManager.Instance;
        if (production != null)
        {
            production.RefreshAutomaticProductionFlowNames();
            production.SyncLegacyFlowSelection();
            production.lastFlowBalance = finished.workers.Count > 0
                ? WorkerFlowAssigner.ApplyBalancedTeam(finished)
                : new TeamBalanceResult { message = "Flow ready — assign workers from the list." };
        }
        SetStatus("Saved: " + WorkerFlowAssigner.FormatFlow(finished));
        WorkerAssignmentLinkVisuals.SetFocusedFlow(finished);

        var screen = FindObjectOfType<ManagementScreenController>();
        if (screen != null)
            screen.ResumeAfterWorldCapture();
        RefreshWorkersUi();
        return true;
    }

    public void CancelFlowCapture()
    {
        if (capturedFlow == null) return;
        ProductionFlowPlan cancelled = capturedFlow;
        bool wasNew = capturingNewFlow;
        capturedFlow = null;
        capturingNewFlow = false;

        foreach (var original in capturedOriginalOutputs)
        {
            StationNode node = StationNode.EnsureOn(original.Key);
            if (node != null) node.SetOutput(original.Value);
        }
        capturedOriginalOutputs.Clear();

        ProductionManager production = ProductionManager.Instance;
        if (wasNew)
        {
            if (production != null)
                production.RemoveProductionFlow(cancelled);
            SetStatus("Flow creation cancelled.");
        }
        else
        {
            cancelled.stations = new List<GameObject>(editBackupStations);
            cancelled.stepIds = new List<string>(editBackupStepIds);
            cancelled.connections = new List<ProductionFlowConnection>();
            foreach (ProductionFlowConnection connection in editBackupConnections)
                cancelled.connections.Add(new ProductionFlowConnection(connection.from, connection.to));
            foreach (var pair in editBackupOutputs)
            {
                StationNode node = StationNode.EnsureOn(pair.Key);
                if (node != null) node.SetOutput(pair.Value);
            }
            if (production != null && cancelled.workers.Count > 0)
                production.lastFlowBalance = WorkerFlowAssigner.ApplyBalancedTeam(cancelled);
            SetStatus("Flow edit cancelled — previous route restored.");
        }

        editBackupStations.Clear();
        editBackupStepIds.Clear();
        editBackupConnections.Clear();
        editBackupOutputs.Clear();
        activeFlowNode = null;
        ClearFlowCaptureHighlights();
        SetFlowCaptureHudVisible(false);

        var screen = FindObjectOfType<ManagementScreenController>();
        if (screen != null && modeManager != null && modeManager.CurrentMode == GameModeManager.Mode.Manage)
            screen.ResumeAfterWorldCapture();
        RefreshWorkersUi();
    }

    void AddCapturedFlowStation(StationNode node)
    {
        if (capturedFlow == null || node == null) return;
        string stationId = WorkerFlowAssigner.GetStationId(node.gameObject);
        if (string.IsNullOrEmpty(stationId))
        {
            SetStatus("That object cannot be used in a production flow.");
            return;
        }
        if (capturedFlow.stations.Contains(node.gameObject))
        {
            bool removeNode = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (removeNode)
            {
                capturedFlow.connections.RemoveAll(connection => connection == null
                    || connection.from == node.gameObject || connection.to == node.gameObject);
                capturedFlow.stations.Remove(node.gameObject);
                WorkerFlowAssigner.RebuildStepIdsFromStations(capturedFlow);
                activeFlowNode = capturedFlow.stations.Count > 0
                    ? StationNode.EnsureOn(capturedFlow.stations[capturedFlow.stations.Count - 1]) : null;
                SetStatus("Removed node " + node.DisplayName + " and its connected branches.");
                RefreshFlowCaptureHud();
                RefreshWorkersUi();
                return;
            }
            activeFlowNode = activeFlowNode == node ? null : node;
            SetStatus(activeFlowNode == null ? "Node deselected."
                : "Selected " + node.DisplayName + ". Drag from it to another station to add a path.");
            RefreshFlowCaptureHud();
            RefreshWorkersUi();
            return;
        }
        if (capturedFlow.stations.Count >= WorkerFlowAssigner.MaxSteps)
        {
            SetStatus("This flow has reached the " + WorkerFlowAssigner.MaxSteps + " station limit.");
            return;
        }

        capturedFlow.stations.Add(node.gameObject);
        capturedFlow.stepIds.Add(stationId);
        activeFlowNode = node;
        WorkerFlowAssigner.RebuildStepIdsFromStations(capturedFlow);
        SetStatus("Added " + node.DisplayName + " as a flow node. Drag from it to create a path.");
        RefreshFlowCaptureHud();
        RefreshWorkersUi();
    }

    void UndoCapturedFlowStep()
    {
        if (capturedFlow == null) return;
        CancelOutputDrag();
        if (capturedFlow.connections.Count > 0)
        {
            ProductionFlowConnection last = capturedFlow.connections[capturedFlow.connections.Count - 1];
            capturedFlow.connections.RemoveAt(capturedFlow.connections.Count - 1);
            if (last != null)
            {
                bool stillConnected = capturedFlow.connections.Exists(edge => edge != null
                    && (edge.from == last.to || edge.to == last.to));
                if (!stillConnected) capturedFlow.stations.Remove(last.to);
                activeFlowNode = last.from != null ? StationNode.EnsureOn(last.from) : null;
            }
        }
        else if (capturedFlow.stations.Count > 0)
        {
            capturedFlow.stations.RemoveAt(capturedFlow.stations.Count - 1);
            activeFlowNode = capturedFlow.stations.Count > 0
                ? StationNode.EnsureOn(capturedFlow.stations[capturedFlow.stations.Count - 1]) : null;
        }
        WorkerFlowAssigner.RebuildStepIdsFromStations(capturedFlow);
        RefreshFlowCaptureHud();
        RefreshWorkersUi();
        WorkerAssignmentLinkVisuals.NotifyLinksChanged();
        SetStatus("Removed the last flow step. Continue from the previous station.");
    }

    void ClearCapturedFlow()
    {
        if (capturedFlow == null || capturingNewFlow) return;
        CancelOutputDrag();
        capturedFlow.connections.Clear();
        capturedFlow.stations.Clear();
        capturedFlow.stepIds.Clear();
        capturedFlow.graphInitialized = true;
        activeFlowNode = null;
        SetStatus("Flow cleared. Add a new route, Finish to save, or Cancel to restore it.");
        RefreshFlowCaptureHud();
        RefreshWorkersUi();
        WorkerAssignmentLinkVisuals.NotifyLinksChanged();
    }

    bool CanConnectCapturedFlowStations(StationNode from, StationNode to, out string reason)
    {
        reason = "That flow connection is not valid.";
        if (capturedFlow == null || from == null || to == null)
        {
            reason = "Release over another station to create a flow path.";
            return false;
        }
        if (from == to)
        {
            reason = "A flow node cannot connect to itself.";
            return false;
        }
        if (string.IsNullOrEmpty(WorkerFlowAssigner.GetStationId(from.gameObject))
            || string.IsNullOrEmpty(WorkerFlowAssigner.GetStationId(to.gameObject)))
        {
            reason = "Both ends of a flow path must be production stations.";
            return false;
        }
        int newNodes = (capturedFlow.stations.Contains(from.gameObject) ? 0 : 1)
            + (capturedFlow.stations.Contains(to.gameObject) ? 0 : 1);
        if (capturedFlow.stations.Count + newNodes > WorkerFlowAssigner.MaxSteps)
        {
            reason = "This flow has reached the " + WorkerFlowAssigner.MaxSteps + " station limit.";
            return false;
        }
        if (capturedFlow.HasConnection(from.gameObject, to.gameObject))
        {
            reason = "Those flow nodes are already connected.";
            return false;
        }
        if (WouldCreateFlowCycle(capturedFlow, from.gameObject, to.gameObject))
        {
            reason = "That path would create a loop. Production flows must remain acyclic.";
            return false;
        }
        if (!CanLinkOutput(from, to, out reason, false))
            return false;
        return true;
    }

    void TryConnectCapturedFlowStations(StationNode from, StationNode to)
    {
        if (!CanConnectCapturedFlowStations(from, to, out string reason))
        {
            SetStatus(reason);
            return;
        }
        AddCapturedFlowNodeIfMissing(from);
        AddCapturedFlowNodeIfMissing(to);
        if (!capturedFlow.AddConnection(from.gameObject, to.gameObject))
        {
            SetStatus("Those flow nodes are already connected.");
            return;
        }

        activeFlowNode = to;
        WorkerFlowAssigner.RebuildStepIdsFromStations(capturedFlow);
        SetStatus("Flow path added: " + from.DisplayName + " to " + to.DisplayName
            + ". Drag from " + from.DisplayName + " again to create a split.");
        RefreshFlowCaptureHud();
        RefreshWorkersUi();
    }

    void AddCapturedFlowNodeIfMissing(StationNode node)
    {
        if (capturedFlow == null || node == null || capturedFlow.stations.Contains(node.gameObject)) return;
        capturedFlow.stations.Add(node.gameObject);
        string stationId = WorkerFlowAssigner.GetStationId(node.gameObject);
        if (!string.IsNullOrEmpty(stationId)) capturedFlow.stepIds.Add(stationId);
    }

    static bool WouldCreateFlowCycle(ProductionFlowPlan flow, GameObject from, GameObject to)
    {
        if (flow == null || from == null || to == null || from == to) return true;
        var open = new Stack<GameObject>();
        var visited = new HashSet<GameObject>();
        open.Push(to);
        while (open.Count > 0)
        {
            GameObject current = open.Pop();
            if (current == from) return true;
            if (current == null || !visited.Add(current)) continue;
            foreach (GameObject next in flow.GetOutgoing(current))
                if (next != null) open.Push(next);
        }
        return false;
    }

    static string ValidateFlowGraph(ProductionFlowPlan flow)
    {
        if (flow == null || flow.stations == null || flow.stations.Count == 0)
            return "A flow needs at least one station.";
        flow.Clean();
        if (flow.stations.Count > 1 && flow.connections.Count == 0)
            return "Connect the flow nodes before finishing.";
        foreach (ProductionFlowConnection connection in flow.connections)
            if (connection != null && WouldCreateFlowCycleIgnoringEdge(flow, connection.from, connection.to, connection))
                return "This flow contains a loop. Remove the looping branch.";
        return "";
    }

    static bool WouldCreateFlowCycleIgnoringEdge(ProductionFlowPlan flow, GameObject from, GameObject to,
        ProductionFlowConnection ignored)
    {
        var open = new Stack<GameObject>();
        var visited = new HashSet<GameObject>();
        open.Push(to);
        while (open.Count > 0)
        {
            GameObject current = open.Pop();
            if (current == from) return true;
            if (current == null || !visited.Add(current)) continue;
            foreach (ProductionFlowConnection connection in flow.connections)
                if (connection != null && connection != ignored && connection.from == current && connection.to != null)
                    open.Push(connection.to);
        }
        return false;
    }

    static void RefreshWorkersUi()
    {
        WorkersUI workersUi = FindObjectOfType<WorkersUI>();
        if (workersUi != null) workersUi.RefreshFlowOnly();
    }

    void EnsureFlowCaptureHud()
    {
        Canvas flowCanvas = ResolvePersistentPlayerCanvas();
        if (flowCanvas != null)
        {
            playerUICanvas = flowCanvas;
            if (flowCaptureHud != null && flowCaptureHud.transform.parent != flowCanvas.transform)
                flowCaptureHud.transform.SetParent(flowCanvas.transform, false);
        }

        if (flowCaptureHud != null && flowCapturePath != null && flowCaptureFinishButton != null)
        {
            LayoutFlowCaptureHud();
            return;
        }
        if (playerUICanvas == null) return;

        Transform existing = playerUICanvas.transform.Find("FlowCaptureHUD");
        if (existing != null)
        {
            flowCaptureHud = existing.gameObject;
            RectTransform existingRect = flowCaptureHud.GetComponent<RectTransform>();
            flowCaptureTitle = existing.Find("Title")?.GetComponent<TextMeshProUGUI>();
            flowCapturePath = existing.Find("Path")?.GetComponent<TextMeshProUGUI>();
            flowCaptureFinishButton = existing.Find("Buttons/Finish")?.GetComponent<Button>();
            flowCaptureCancelButton = existing.Find("Buttons/Cancel")?.GetComponent<Button>();
            LayoutFlowCaptureHud();
            WireFlowCaptureButtons();
            return;
        }

        flowCaptureHud = new GameObject("FlowCaptureHUD", typeof(RectTransform), typeof(Image));
        flowCaptureHud.transform.SetParent(playerUICanvas.transform, false);
        var rect = (RectTransform)flowCaptureHud.transform;
        rect.anchorMin = new Vector2(0.5f, 1f);
        rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -70f);
        rect.sizeDelta = new Vector2(760f, 220f);
        var bg = flowCaptureHud.GetComponent<Image>();
        bg.color = new Color(0.1f, 0.12f, 0.18f, 0.94f);

        var vlg = flowCaptureHud.AddComponent<VerticalLayoutGroup>();
        vlg.padding = new RectOffset(14, 14, 10, 10);
        vlg.spacing = 6;
        vlg.childAlignment = TextAnchor.UpperCenter;
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        flowCaptureTitle = MakeCaptureLabel(flowCaptureHud.transform, "Title", "Create Flow Graph", 15f, FontStyles.Bold);
        flowCapturePath = MakeCaptureLabel(flowCaptureHud.transform, "Path", "No stations yet", 13f, FontStyles.Normal);

        var buttons = new GameObject("Buttons", typeof(RectTransform));
        buttons.transform.SetParent(flowCaptureHud.transform, false);
        var hlg = buttons.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing = 10;
        hlg.childAlignment = TextAnchor.MiddleCenter;
        hlg.childControlWidth = true;
        hlg.childControlHeight = true;
        hlg.childForceExpandWidth = false;
        hlg.childForceExpandHeight = true;
        var buttonsLe = buttons.AddComponent<LayoutElement>();
        buttonsLe.minHeight = 32f;
        buttonsLe.preferredHeight = 32f;

        flowCaptureFinishButton = MakeCaptureButton(buttons.transform, "Finish", new Color(0.22f, 0.38f, 0.48f, 1f));
        flowCaptureCancelButton = MakeCaptureButton(buttons.transform, "Cancel", new Color(0.20f, 0.23f, 0.29f, 1f));
        LayoutFlowCaptureHud();
        WireFlowCaptureButtons();
        flowCaptureHud.transform.SetAsLastSibling();
        flowCaptureHud.SetActive(false);
    }

    Canvas ResolvePersistentPlayerCanvas()
    {
        ManagementScreenController screen = FindFirstObjectByType<ManagementScreenController>(
            FindObjectsInactive.Include);
        Transform managementRoot = screen != null && screen.managementPanel != null
            ? screen.managementPanel.transform : null;
        bool IsManagementChild(Canvas candidate) => candidate != null
            && managementRoot != null
            && (candidate.transform == managementRoot
                || candidate.transform.IsChildOf(managementRoot));

        var playerUi = GameObject.Find("PlayerUI");
        if (playerUi != null)
        {
            Canvas canvas = playerUi.GetComponent<Canvas>();
            if (canvas == null) canvas = playerUi.GetComponentInChildren<Canvas>(true);
            if (canvas != null && !IsManagementChild(canvas)) return canvas;
        }

        TitleScreenController title = FindFirstObjectByType<TitleScreenController>(FindObjectsInactive.Include);
        if (title != null && title.inGameUIRoot != null)
        {
            Canvas canvas = title.inGameUIRoot.GetComponent<Canvas>();
            if (canvas == null) canvas = title.inGameUIRoot.GetComponentInChildren<Canvas>(true);
            if (canvas != null && !IsManagementChild(canvas)) return canvas;
        }

        Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include,
            FindObjectsSortMode.None);
        for (int i = 0; i < canvases.Length; i++)
        {
            Canvas canvas = canvases[i];
            if (canvas == null || !canvas.isRootCanvas || IsManagementChild(canvas)
                || canvas.gameObject.name.Contains("Title")) continue;
            return canvas;
        }

        return playerUICanvas != null && !IsManagementChild(playerUICanvas)
            ? playerUICanvas : null;
    }

    void LayoutFlowCaptureHud()
    {
        if (playerUICanvas == null) playerUICanvas = flowCaptureHud.GetComponentInParent<Canvas>();
        if (playerUICanvas == null) return;
        var rect = flowCaptureHud.GetComponent<RectTransform>();
        var panelSize = flowCaptureHud.GetComponent<LayoutElement>();
        if (panelSize == null) panelSize = flowCaptureHud.AddComponent<LayoutElement>();
        panelSize.ignoreLayout = true;
        var fitter = flowCaptureHud.GetComponent<ContentSizeFitter>();
        if (fitter != null) fitter.enabled = false;
        rect.localScale = Vector3.one;
        rect.anchorMin = new Vector2(0.5f, 1f);
        rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -70f);
        float canvasWidth = ((RectTransform)playerUICanvas.transform).rect.width;
        rect.sizeDelta = new Vector2(Mathf.Min(760f, Mathf.Max(0f, canvasWidth - 40f)), 220f);
        flowCaptureHud.GetComponent<Image>().color = new Color(0.075f, 0.09f, 0.12f, 0.98f);
        var layout = flowCaptureHud.GetComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(20, 20, 16, 16);
        layout.spacing = 8f;
        layout.childForceExpandHeight = false;
        var instructions = flowCaptureHud.transform.Find("Instructions")?.GetComponent<TextMeshProUGUI>();
        if (instructions == null)
            instructions = MakeCaptureLabel(flowCaptureHud.transform, "Instructions", "", 11f, FontStyles.Normal);
        // The input icons carry the interaction instructions. Keep this legacy
        // label hidden so the text does not repeat or force a second icon row.
        instructions.text = string.Empty;
        instructions.gameObject.SetActive(false);
        InputPromptLibrary.ApplyInlineInstruction(
            flowCaptureHud.transform,
            "DRAG: Connect    LMB: Select    CTRL: Remove");
        Transform inlineInstructions = flowCaptureHud.transform.Find("InlineInputInstruction");
        if (inlineInstructions != null)
            inlineInstructions.SetSiblingIndex(2);
        foreach (TextMeshProUGUI label in new[] { flowCaptureTitle, flowCapturePath })
        {
            if (label == null) continue;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.textWrappingMode = TextWrappingModes.Normal;
            LayoutElement labelSize = label.GetComponent<LayoutElement>();
            labelSize.minHeight = label == flowCaptureTitle ? 28f : 30f;
            labelSize.preferredHeight = label == flowCaptureTitle ? 28f : 34f;
            label.fontSize = label == flowCaptureTitle ? 20f : 16f;
        }
        if (flowCapturePath != null) flowCapturePath.color = new Color(0.78f, 0.83f, 0.89f, 1f);
        Transform buttons = flowCaptureHud.transform.Find("Buttons");
        if (buttons != null)
        {
            Button back = buttons.Find("Back Step")?.GetComponent<Button>();
            if (back == null)
            {
                back = MakeCaptureButton(buttons, "Back Step", new Color(0.20f, 0.23f, 0.29f, 1f));
                back.onClick.AddListener(UndoCapturedFlowStep);
            }
            back.interactable = capturedFlow != null && capturedFlow.stations.Count > 0;
            GameIconLibrary.ApplyToButton(back, GameIconId.Previous, 18f, 8f);
            var instructionRow = flowCaptureHud.transform.Find("InlineInputInstruction");
            LayoutElement instructionRowSize = instructionRow != null
                ? instructionRow.GetComponent<LayoutElement>() : null;
            if (instructionRowSize != null)
            {
                instructionRowSize.minHeight = 38f;
                instructionRowSize.preferredHeight = 38f;
            }
            foreach (Button control in buttons.GetComponentsInChildren<Button>(true))
            {
                var label = control.GetComponentInChildren<TextMeshProUGUI>(true);
                if (label == null) continue;
                label.enableAutoSizing = false;
                label.fontSize = 15f;
                label.textWrappingMode = TextWrappingModes.NoWrap;
                var controlSize = control.GetComponent<LayoutElement>();
                if (controlSize != null)
                {
                    controlSize.minWidth = 144f;
                    controlSize.preferredWidth = 144f;
                    controlSize.minHeight = 42f;
                    controlSize.preferredHeight = 42f;
                }
            }
            Button clear = buttons.Find("Clear Flow")?.GetComponent<Button>();
            if (clear != null)
            {
                clear.gameObject.SetActive(false);
                Destroy(clear.gameObject);
            }
            if (flowCaptureCancelButton != null) flowCaptureCancelButton.transform.SetSiblingIndex(0);
            back.transform.SetSiblingIndex(1);
            if (flowCaptureFinishButton != null) flowCaptureFinishButton.transform.SetAsLastSibling();
            var size = buttons.GetComponent<LayoutElement>();
            size.minHeight = 42f;
            size.preferredHeight = 42f;
            size.flexibleHeight = 0f;
            buttons.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
        }
        foreach (Button button in new[] { flowCaptureFinishButton, flowCaptureCancelButton })
        {
            if (button == null) continue;
            var size = button.GetComponent<LayoutElement>();
            size.minWidth = 144f;
            size.preferredWidth = 144f;
            size.minHeight = 42f;
            size.preferredHeight = 42f;
            size.flexibleHeight = 0f;
            button.GetComponent<Image>().color = button == flowCaptureFinishButton
                ? new Color(0.22f, 0.38f, 0.48f, 1f) : new Color(0.20f, 0.23f, 0.29f, 1f);
            button.GetComponentInChildren<TextMeshProUGUI>().fontSize = 15f;
        }
    }

    void WireFlowCaptureButtons()
    {
        if (flowCaptureFinishButton != null)
        {
            flowCaptureFinishButton.onClick.RemoveAllListeners();
            flowCaptureFinishButton.onClick.AddListener(() => FinishFlowCapture());
        }
        if (flowCaptureCancelButton != null)
        {
            flowCaptureCancelButton.onClick.RemoveAllListeners();
            flowCaptureCancelButton.onClick.AddListener(CancelFlowCapture);
        }
    }

    static TextMeshProUGUI MakeCaptureLabel(Transform parent, string name, string text, float size, FontStyles style)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var tmp = go.AddComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        tmp.text = text;
        tmp.fontSize = size;
        tmp.fontStyle = style;
        tmp.color = Color.white;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.raycastTarget = false;
        var le = go.AddComponent<LayoutElement>();
        le.minHeight = size + 6f;
        le.preferredHeight = size + 6f;
        return tmp;
    }

    static Button MakeCaptureButton(Transform parent, string label, Color color)
    {
        var go = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);
        go.GetComponent<Image>().color = color;
        var le = go.AddComponent<LayoutElement>();
        le.minWidth = 110f;
        le.preferredWidth = 110f;
        le.minHeight = 30f;

        var textGo = new GameObject("Text", typeof(RectTransform));
        textGo.transform.SetParent(go.transform, false);
        var rt = textGo.GetComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        var tmp = textGo.AddComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        tmp.text = label;
        tmp.fontSize = 14f;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = Color.white;
        tmp.raycastTarget = false;
        Button button = go.GetComponent<Button>();
        GameIconLibrary.ApplyToButton(button,
            label == "Finish" ? GameIconId.Checkmark : label == "Back Step" ? GameIconId.Previous : GameIconId.Cross,
            18f, 8f);
        return button;
    }

    void RefreshFlowCaptureHud()
    {
        EnsureFlowCaptureHud();
        RefreshFlowCaptureHighlights();
        if (flowCaptureHud == null || capturedFlow == null) return;
        if (flowCaptureTitle != null)
        {
            string verb = capturingNewFlow ? "Creating" : "Editing";
            flowCaptureTitle.text = verb + " \"" + capturedFlow.flowName + "\"";
        }
        if (flowCapturePath != null)
        {
            if (capturedFlow.stations.Count == 0)
            {
                flowCapturePath.text = "No connections yet";
            }
            else
            {
                string active = activeFlowNode != null ? activeFlowNode.DisplayName : "none";
                flowCapturePath.text = "Active: " + active + "  •  " + capturedFlow.stations.Count
                    + " stations  •  " + capturedFlow.connections.Count + " connections";
            }
        }
        if (flowCaptureFinishButton != null)
            flowCaptureFinishButton.interactable = !capturingNewFlow || capturedFlow.stations.Count > 0;
    }

    static string FormatFlowGraph(ProductionFlowPlan flow)
    {
        if (flow == null || flow.stations == null || flow.stations.Count == 0) return "No nodes";
        flow.EnsureLegacyConnections();
        if (flow.connections.Count == 0)
            return "Node: " + StationNode.EnsureOn(flow.stations[0]).DisplayName;

        var parts = new List<string>();
        foreach (ProductionFlowConnection connection in flow.connections)
        {
            if (connection == null || connection.from == null || connection.to == null) continue;
            string from = StationNode.EnsureOn(connection.from).DisplayName;
            string to = StationNode.EnsureOn(connection.to).DisplayName;
            parts.Add(from + " → " + to);
        }
        return string.Join("  |  ", parts);
    }

    void RefreshFlowCaptureHighlights()
    {
        ClearFlowCaptureHighlights();
        if (capturedFlow == null) return;

        if (capturedFlow.stations != null)
        {
            for (int i = 0; i < capturedFlow.stations.Count; i++)
            {
                GameObject station = capturedFlow.stations[i];
                if (station == null) continue;

                var highlight = StationSelectionHighlight.EnsureOn(station);
                if (highlight == null) continue;

                highlight.highlightColor = activeFlowNode != null && activeFlowNode.gameObject == station
                    ? new Color(1f, 0.72f, 0.12f, 1f)
                    : new Color(0.35f, 1.1f, 0.45f, 1f);
                highlight.SetSelected(true);
                flowCaptureHighlights.Add(highlight);
            }
        }

        // Live draft path on the kitchen floor as stations are clicked.
        WorkerAssignmentLinkVisuals.SetFocusedFlow(capturedFlow);
    }

    void ClearFlowCaptureHighlights()
    {
        for (int i = 0; i < flowCaptureHighlights.Count; i++)
        {
            if (flowCaptureHighlights[i] != null)
                flowCaptureHighlights[i].SetSelected(false);
        }
        flowCaptureHighlights.Clear();
    }

    void SetFlowCaptureHudVisible(bool show)
    {
        EnsureFlowCaptureHud();
        if (flowCaptureHud != null && flowCaptureHud.activeSelf != show)
            flowCaptureHud.SetActive(show);
    }

    void RefreshWorkflowDecisionHud()
    {
        SetWorkflowDecisionHudVisible(false);
    }

    StationNode GetStationUnderPointer()
    {
        if (Camera.main == null || IsPointerOverUI()) return null;
        Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
        if (IsCapturingFlow) return FindFlowStationUnderRay(ray);
        return FindSelectableStationUnderRay(ray);
    }

    StationNode FindSelectableStationUnderRay(Ray ray)
    {
        Physics.SyncTransforms();
        // Use Build mode's object resolver first. It accounts for station
        // colliders, counter slots, and floor footprints, keeping the same placed
        // object under the pointer selected in both modes.
        BuildPlacer buildPlacer = FindFirstObjectByType<BuildPlacer>(FindObjectsInactive.Include);
        if (buildPlacer != null)
        {
            StationNode placedStation = FindStationOnPlacedObject(
                buildPlacer.GetBuildObjectUnderPointer());
            if (placedStation != null)
                return placedStation;
        }

        // Unlike flow editing, selecting a station does not require it to already
        // belong to a flow. Scan remaining station colliders if Build mode's
        // resolver did not find a station.
        RaycastHit[] hits = Physics.RaycastAll(ray, 500f, -1, QueryTriggerInteraction.Collide);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            if (IsInteractionHighlightCollider(hit.collider)) continue;
            StationNode node = StationNode.FindFromCollider(hit.collider);
            if (node != null && node.gameObject.activeInHierarchy)
                return node;
        }

        // Some station models have no collider on the visible mesh. Use the
        // rendered model bounds as a fallback, excluding the green worker
        // interaction tiles so those highlights never become click targets.
        StationNode nearestStation = null;
        float nearestDistance = float.MaxValue;
        StationNode[] stations = FindObjectsByType<StationNode>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (StationNode station in stations)
        {
            if (station == null || !station.gameObject.activeInHierarchy
                || !TryGetFlowStationBounds(station.gameObject, out Bounds bounds)
                || !bounds.IntersectRay(ray, out float distance))
                continue;

            if (distance < nearestDistance)
            {
                nearestStation = station;
                nearestDistance = distance;
            }
        }

        return nearestStation;
    }

    static StationNode FindStationOnPlacedObject(GameObject placedObject)
    {
        if (placedObject == null) return null;
        StationNode node = placedObject.GetComponent<StationNode>()
            ?? placedObject.GetComponentInChildren<StationNode>(true);
        if (node != null) return node;

        Component station = placedObject.GetComponentInChildren<FreezerStation>(true);
        if (station == null) station = placedObject.GetComponentInChildren<GrillStation>(true);
        if (station == null) station = placedObject.GetComponentInChildren<PantryStation>(true);
        if (station == null) station = placedObject.GetComponentInChildren<AssemblyStation>(true);
        if (station == null) station = placedObject.GetComponentInChildren<CuttingStation>(true);
        if (station == null) station = placedObject.GetComponentInChildren<FryerStation>(true);
        if (station == null) station = placedObject.GetComponentInChildren<DrinkStation>(true);
        if (station == null) station = placedObject.GetComponentInChildren<HeatLampStation>(true);
        if (station == null) station = placedObject.GetComponentInChildren<Register>(true);
        return station != null ? StationNode.EnsureOn(station.gameObject) : null;
    }

    StationNode FindFlowStationUnderRay(Ray ray)
    {
        Physics.SyncTransforms();
        // Reuse Build mode's object resolver first so flow capture targets the
        // same placed station, including stations selected through their floor
        // footprint or a counter slot.
        BuildPlacer buildPlacer = FindFirstObjectByType<BuildPlacer>(FindObjectsInactive.Include);
        if (buildPlacer != null)
        {
            StationNode placedStation = FindStationOnPlacedObject(
                buildPlacer.GetBuildObjectUnderPointer());
            if (IsValidFlowStation(placedStation))
                return placedStation;
        }

        // Flow capture must inspect every physics layer. The configured click
        // mask is used for ordinary interaction and can exclude colliders on
        // station prefab children, which makes clicks and drags appear ignored.
        RaycastHit[] hits = Physics.RaycastAll(ray, 500f, -1, QueryTriggerInteraction.Collide);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (RaycastHit hit in hits)
        {
            if (IsInteractionHighlightCollider(hit.collider)) continue;
            StationNode node = StationNode.FindFromCollider(hit.collider);
            if (IsValidFlowStation(node)) return node;
        }
        // Some two-tile stations only expose a collider over one half of their
        // model. If the pointer is over the other half, use the station's full
        // rendered and grid footprint as a drop target instead of requiring a
        // precise collider hit.
        StationNode nearest = null;
        float nearestDistance = float.MaxValue;
        StationNode[] stations = FindObjectsByType<StationNode>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (StationNode station in stations)
        {
            if (!IsValidFlowStation(station)) continue;
            if (!TryGetFlowStationBounds(station.gameObject, out Bounds bounds)) continue;
            if (!bounds.IntersectRay(ray, out float distance)) continue;
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = station;
            }
        }
        return nearest;
    }

    StationNode FindStationAtPointer(Ray ray)
    {
        Physics.SyncTransforms();
        // During flow capture, prefer the station on the first collider under
        // the pointer. The bounds fallback handles station surfaces without a
        // collider, but can overlap the neighboring Freezer/Grill footprints.
        if (Physics.Raycast(ray, out RaycastHit hit, 500f, clickLayer))
        {
            if (!IsInteractionHighlightCollider(hit.collider))
            {
                StationNode direct = StationNode.FindFromCollider(hit.collider);
                if (IsValidFlowStation(direct)) return direct;
            }
        }
        return FindFlowStationUnderRay(ray);
    }

    static bool IsInteractionHighlightCollider(Collider collider)
    {
        if (collider == null) return false;
        StationInteractionTiles tiles = collider.GetComponentInParent<StationInteractionTiles>();
        Transform highlight = tiles != null && tiles.buildModeHighlight != null
            ? tiles.buildModeHighlight.transform : null;
        return highlight != null
            && (collider.transform == highlight || collider.transform.IsChildOf(highlight));
    }

    StationNode FindFlowCaptureStartStation(Ray ray)
    {
        return FindStationAtPointer(ray);
    }

    StationNode FindFlowCaptureDropStation(Ray ray)
    {
        return FindStationAtPointer(ray);
    }

    static bool IsValidFlowStation(StationNode station)
    {
        if (station == null || !station.gameObject.activeInHierarchy) return false;
        if (string.IsNullOrEmpty(WorkerFlowAssigner.GetStationId(station.gameObject))) return false;
        Register register = station.GetComponent<Register>()
            ?? station.GetComponentInChildren<Register>(true);
        return register == null || register.IsPlacedRegister;
    }

    static bool TryGetFlowStationBounds(GameObject station, out Bounds bounds)
    {
        bounds = new Bounds();
        if (station == null) return false;

        bool found = false;
        StationInteractionTiles interactionTiles = station.GetComponent<StationInteractionTiles>();
        Transform interactionHighlight = interactionTiles != null
            && interactionTiles.buildModeHighlight != null
                ? interactionTiles.buildModeHighlight.transform : null;
        foreach (Renderer renderer in station.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy
                || renderer is LineRenderer
                || renderer.GetComponentInParent<Canvas>() != null
                || renderer.gameObject.name.EndsWith("_Rim")
                || (interactionHighlight != null
                    && (renderer.transform == interactionHighlight
                        || renderer.transform.IsChildOf(interactionHighlight)))) continue;
            if (!found) { bounds = renderer.bounds; found = true; }
            else bounds.Encapsulate(renderer.bounds);
        }

        foreach (Collider collider in station.GetComponentsInChildren<Collider>(true))
        {
            if (collider == null || !collider.enabled || collider.isTrigger
                || collider.GetComponentInParent<Canvas>() != null
                || (interactionHighlight != null
                    && (collider.transform == interactionHighlight
                        || collider.transform.IsChildOf(interactionHighlight)))) continue;
            if (!found) { bounds = collider.bounds; found = true; }
            else bounds.Encapsulate(collider.bounds);
        }

        if (found)
            bounds.Expand(new Vector3(0.12f, 0.08f, 0.12f));
        return found;
    }

    void SetWorkflowDecisionHudVisible(bool show)
    {
        if (workflowDecisionHud != null && workflowDecisionHud.activeSelf != show)
            workflowDecisionHud.SetActive(show);
    }

    void SetStatus(string msg)
    {
        if (statusText != null) statusText.text = msg;
    }

    static bool IsPointerOverUI(StationNode allowedStationPreview = null)
    {
        // While drawing a flow, only actual controls should consume pointer
        // input. Decorative overlays and transparent HUD backgrounds otherwise
        // intercept the initial press or release and cancel the world drag.
        if (Instance != null && Instance.IsCapturingFlow)
        {
            var eventSystem = UnityEngine.EventSystems.EventSystem.current;
            if (eventSystem == null) return false;
            if (flowUiPointerData == null || flowUiEventSystem != eventSystem)
            {
                flowUiEventSystem = eventSystem;
                flowUiPointerData = new UnityEngine.EventSystems.PointerEventData(eventSystem);
            }
            flowUiPointerData.Reset();
            flowUiPointerData.position = Input.mousePosition;
            FlowUiRaycastResults.Clear();
            eventSystem.RaycastAll(flowUiPointerData, FlowUiRaycastResults);
            foreach (var result in FlowUiRaycastResults)
            {
                if (IsStationPreviewFor(result.gameObject, allowedStationPreview))
                    continue;
                Selectable selectable = result.gameObject != null
                    ? result.gameObject.GetComponentInParent<Selectable>() : null;
                if (selectable != null && selectable.IsInteractable())
                    return true;
            }
            return false;
        }
        if (allowedStationPreview == null)
            return UIInputFocusGuard.IsPointerOverInteractiveUI;

        var normalEventSystem = UnityEngine.EventSystems.EventSystem.current;
        if (normalEventSystem == null) return false;
        if (flowUiPointerData == null || flowUiEventSystem != normalEventSystem)
        {
            flowUiEventSystem = normalEventSystem;
            flowUiPointerData = new UnityEngine.EventSystems.PointerEventData(normalEventSystem);
        }
        flowUiPointerData.Reset();
        flowUiPointerData.position = Input.mousePosition;
        FlowUiRaycastResults.Clear();
        normalEventSystem.RaycastAll(flowUiPointerData, FlowUiRaycastResults);

        InventoryUI inventoryUI = UnityEngine.Object.FindFirstObjectByType<InventoryUI>(FindObjectsInactive.Include);
        ManagementScreenController managementScreen = UnityEngine.Object.FindFirstObjectByType<ManagementScreenController>(FindObjectsInactive.Include);
        foreach (var result in FlowUiRaycastResults)
        {
            GameObject hit = result.gameObject;
            if (hit == null || IsStationPreviewFor(hit, allowedStationPreview)) continue;

            if (hit.GetComponentInParent<Selectable>() != null)
                return true;

            Canvas hitCanvas = hit.GetComponentInParent<Canvas>();
            if (hitCanvas != null && hitCanvas.renderMode == RenderMode.WorldSpace)
                continue;

            bool insideBuildPanel = inventoryUI != null && inventoryUI.IsPanelOpen
                && inventoryUI.panel != null && hit.transform.IsChildOf(inventoryUI.panel.transform);
            bool insideBusinessPanel = managementScreen != null && managementScreen.IsOpen
                && managementScreen.managementPanel != null
                && hit.transform.IsChildOf(managementScreen.managementPanel.transform);
            if (insideBuildPanel || insideBusinessPanel) continue;
            return true;
        }
        return false;
    }

    static bool IsStationPreviewFor(GameObject hit, StationNode station)
    {
        if (hit == null || station == null) return false;
        FlowStationRecipePreviewBadge preview = hit.GetComponentInParent<FlowStationRecipePreviewBadge>();
        return preview != null && preview.station == station;
    }

    static bool IsPointerOverStationPreview(StationNode station)
    {
        var eventSystem = UnityEngine.EventSystems.EventSystem.current;
        if (station == null || eventSystem == null) return false;
        if (flowUiPointerData == null || flowUiEventSystem != eventSystem)
        {
            flowUiEventSystem = eventSystem;
            flowUiPointerData = new UnityEngine.EventSystems.PointerEventData(eventSystem);
        }
        flowUiPointerData.Reset();
        flowUiPointerData.position = Input.mousePosition;
        FlowUiRaycastResults.Clear();
        eventSystem.RaycastAll(flowUiPointerData, FlowUiRaycastResults);
        foreach (var result in FlowUiRaycastResults)
            if (IsStationPreviewFor(result.gameObject, station)) return true;
        return false;
    }

    void EnsurePopup()
    {
        if (stationPopup != null && stationPopup == boundStationPopup
            && productionDiagramRoot != null)
            return;
        if (stationPopup == null)
        {
            stationPopup = FindExistingStationPopup();
            if (stationPopup != null)
                usingScenePopup = true;
        }

        if (stationPopup != null)
        {
            // If an old world-space popup exists from a previous version, rebuild as screen UI
            var ownCanvas = stationPopup.GetComponent<Canvas>();
            if (ownCanvas != null && ownCanvas.renderMode == RenderMode.WorldSpace)
            {
                Destroy(stationPopup);
                stationPopup = null;
                usingScenePopup = false;
            }
            else
            {
                var parentCanvas = ResolvePlayerUICanvas();
                if (parentCanvas != null && stationPopup.transform.parent != parentCanvas.transform)
                    stationPopup.transform.SetParent(parentCanvas.transform, false);

                TryImportScenePopup(stationPopup);
                BindPopupReferences();
                EnsureProductionDiagramUI();
                WirePopupButtons();
                ApplyStationPopupTheme();
                boundStationPopup = stationPopup;
                return;
            }
        }

        var parent = ResolvePlayerUICanvas();
        if (parent == null)
        {
            Debug.LogWarning("ManagementModeController: could not find PlayerUI canvas.", this);
            return;
        }

        var popup = StationManagePopup.CreateInCanvas(parent.transform);
        if (popup == null) return;

        popup.CopyReferencesTo(this);
        usingScenePopup = true;
        BindPopupReferences();
        EnsureProductionDiagramUI();
        WirePopupButtons();
        ApplyStationPopupTheme();
        boundStationPopup = stationPopup;
    }

    void ApplyStationPopupTheme()
    {
        if (stationPopup == null) return;
        int childCount = stationPopup.transform.childCount;
        if (themedStationPopup == stationPopup && themedPopupChildCount == childCount)
            return;
        themedStationPopup = stationPopup;
        themedPopupChildCount = childCount;

        Image background = stationPopup.GetComponent<Image>();
        if (background == null) background = stationPopup.AddComponent<Image>();
        background.color = GameUITheme.Panel;
        background.raycastTarget = true;

        Outline outline = stationPopup.GetComponent<Outline>();
        if (outline == null) outline = stationPopup.AddComponent<Outline>();
        outline.effectColor = GameUITheme.Edge;
        outline.effectDistance = new Vector2(1f, -1f);
        outline.useGraphicAlpha = true;

        if (stationTitleText != null)
        {
            stationTitleText.fontStyle |= FontStyles.Bold;
            stationTitleText.fontSize = 20f;
            stationTitleText.color = GameUITheme.TextPrimary;
            stationTitleText.alignment = TextAlignmentOptions.Center;
        }

        GameUITheme.ApplyTo(stationPopup.transform);

        foreach (Image image in stationPopup.GetComponentsInChildren<Image>(true))
        {
            if (image == null) continue;
            string imageName = image.gameObject.name;
            if (image.gameObject == stationPopup)
                image.color = GameUITheme.Panel;
            else if (imageName.Contains("Card"))
                image.color = GameUITheme.Surface;
            else if (imageName == "PreviewFrame")
                image.color = GameUITheme.Charcoal;
            else if (imageName == "StationDiagnostics")
                image.color = GameUITheme.Surface;
        }

        if (stationTitleText != null)
        {
            stationTitleText.fontStyle |= FontStyles.Bold;
            stationTitleText.fontSize = 20f;
            stationTitleText.color = GameUITheme.TextPrimary;
        }
    }

    void TryImportScenePopup(GameObject popupGo)
    {
        if (popupGo == null) return;

        var popup = popupGo.GetComponent<StationManagePopup>();
        if (popup == null) return;

        popup.BindReferences();
        popup.CopyReferencesTo(this);
        usingScenePopup = true;
    }

    GameObject FindExistingStationPopup()
    {
        var popup = FindFirstObjectByType<StationManagePopup>(FindObjectsInactive.Include);
        if (popup != null)
            return popup.gameObject;

        var canvas = ResolvePlayerUICanvas();
        if (canvas == null) return null;

        foreach (var t in canvas.GetComponentsInChildren<Transform>(true))
        {
            if (t != null && t.name == StationManagePopup.PopupObjectName)
                return t.gameObject;
        }

        return null;
    }

    void BindPopupReferences()
    {
        if (stationPopup == null) return;

        TryImportScenePopup(stationPopup);

        var workerList = stationPopup.transform.Find(StationManagePopup.WorkerListName);
        if (workerList != null)
            workerListContainer = workerList;

        var productInfo = stationPopup.transform.Find(StationManagePopup.ProductInfoName);
        if (productInfo != null)
            productInfoText = productInfo.GetComponent<TextMeshProUGUI>();

        var productList = stationPopup.transform.Find(StationManagePopup.ProductListName);
        if (productList != null)
            productListContainer = productList;

        var inventoryInfo = stationPopup.transform.Find(StationManagePopup.InventoryInfoName);
        if (inventoryInfo != null)
            inventoryInfoText = inventoryInfo.GetComponent<TextMeshProUGUI>();

        var stationTitle = stationPopup.transform.Find(StationManagePopup.StationTitleName);
        if (stationTitle != null)
            stationTitleText = stationTitle.GetComponent<TextMeshProUGUI>();

        var workerInfo = stationPopup.transform.Find(StationManagePopup.WorkerInfoName);
        if (workerInfo != null)
            workerInfoText = workerInfo.GetComponent<TextMeshProUGUI>();

        var outputInfo = stationPopup.transform.Find(StationManagePopup.OutputInfoName);
        if (outputInfo != null)
            outputInfoText = outputInfo.GetComponent<TextMeshProUGUI>();

        var status = stationPopup.transform.Find(StationManagePopup.StatusName);
        if (status != null)
            statusText = status.GetComponent<TextMeshProUGUI>();

        foreach (var btn in stationPopup.GetComponentsInChildren<Button>(true))
        {
            switch (btn.gameObject.name)
            {
                case "Assign Worker": assignWorkerButton = btn; break;
                case "Clear Worker": clearWorkerButton = btn; break;
                case "Assign Output": assignOutputButton = btn; break;
                case "Clear Output": clearOutputButton = btn; break;
            }
        }

        var directLabels = new List<TextMeshProUGUI>();
        for (int i = 0; i < stationPopup.transform.childCount; i++)
        {
            var child = stationPopup.transform.GetChild(i);
            var label = child.GetComponent<TextMeshProUGUI>();
            if (label != null)
                directLabels.Add(label);
        }

        if (stationTitleText == null && directLabels.Count > 0) stationTitleText = directLabels[0];
        if (workerInfoText == null && directLabels.Count > 1) workerInfoText = directLabels[1];
        if (outputInfoText == null && directLabels.Count > 2) outputInfoText = directLabels[2];
        if (statusText == null && directLabels.Count > 3) statusText = directLabels[3];
    }

    void WirePopupButtons()
    {
        WireButton(assignWorkerButton, OnAssignWorkerClicked);
        WireButton(clearWorkerButton, OnClearWorkerClicked);
        WireButton(assignOutputButton, OnAssignOutputClicked);
        WireButton(clearOutputButton, OnClearOutputClicked);
    }

    static void WireButton(Button btn, UnityEngine.Events.UnityAction onClick)
    {
        if (btn == null || onClick == null) return;
        btn.onClick.RemoveListener(onClick);
        btn.onClick.AddListener(onClick);
    }

    Canvas ResolvePlayerUICanvas()
    {
        if (playerUICanvas != null) return playerUICanvas;

        // Prefer the scene object named PlayerUI
        var named = GameObject.Find("PlayerUI");
        if (named != null)
        {
            playerUICanvas = named.GetComponent<Canvas>();
            if (playerUICanvas != null) return playerUICanvas;
        }

        // Fallback: TitleScreenController's in-game UI root
        var title = FindObjectOfType<TitleScreenController>();
        if (title != null && title.inGameUIRoot != null)
        {
            playerUICanvas = title.inGameUIRoot.GetComponent<Canvas>();
            if (playerUICanvas != null) return playerUICanvas;
        }

        // Last resort: any root canvas that isn't the title screen
        var canvases = FindObjectsOfType<Canvas>(true);
        foreach (var c in canvases)
        {
            if (c == null || !c.isRootCanvas) continue;
            if (c.gameObject.name.Contains("Title")) continue;
            playerUICanvas = c;
            return c;
        }

        return FindObjectOfType<Canvas>();
    }

    static TextMeshProUGUI CreateLabel(Transform parent, string text, float size)
    {
        var go = new GameObject("Label", typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var tmp = go.AddComponent<TextMeshProUGUI>();
        tmp.text = text;
        tmp.fontSize = size;
        tmp.color = Color.white;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        go.AddComponent<LayoutElement>().minHeight = size + 8;
        return tmp;
    }

    static Button CreateButton(Transform parent, string label, UnityEngine.Events.UnityAction onClick)
    {
        var go = new GameObject(label, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = new Color(0.3f, 0.35f, 0.45f, 1f);
        var btn = go.AddComponent<Button>();
        btn.onClick.AddListener(onClick);
        go.AddComponent<LayoutElement>().minHeight = 36;

        var textGo = new GameObject("Text", typeof(RectTransform));
        textGo.transform.SetParent(go.transform, false);
        var tmp = textGo.AddComponent<TextMeshProUGUI>();
        tmp.text = label;
        tmp.fontSize = 15;
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.color = Color.white;
        tmp.raycastTarget = false;
        if (TMP_Settings.defaultFontAsset != null) tmp.font = TMP_Settings.defaultFontAsset;
        var tr = (RectTransform)textGo.transform;
        tr.anchorMin = Vector2.zero;
        tr.anchorMax = Vector2.one;
        tr.offsetMin = Vector2.zero;
        tr.offsetMax = Vector2.zero;
        if (label == "Clear Flow")
            GameIconLibrary.ApplyToButton(btn, GameIconId.Trash, 18f, 8f);
        else if (label == "Cancel")
            GameIconLibrary.ApplyToButton(btn, GameIconId.Cross, 18f, 8f);
        return btn;
    }

    Button CreateListButton(string label, bool interactable)
    {
        var go = new GameObject("WorkerPick", typeof(RectTransform));
        go.transform.SetParent(workerListContainer, false);
        var img = go.AddComponent<Image>();
        img.color = new Color(0.22f, 0.25f, 0.32f, 1f);
        var btn = go.AddComponent<Button>();
        btn.interactable = interactable;
        go.AddComponent<LayoutElement>().minHeight = 30;

        var textGo = new GameObject("Text", typeof(RectTransform));
        textGo.transform.SetParent(go.transform, false);
        var tmp = textGo.AddComponent<TextMeshProUGUI>();
        tmp.text = label;
        tmp.fontSize = 13;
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
