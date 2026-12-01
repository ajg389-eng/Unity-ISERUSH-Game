using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

public sealed class FlowStationRecipePreviewBadge : MonoBehaviour
{
    public StationNode station;
    public ItemDefinition item;
    public bool isInput;
}

/// <summary>
/// Draws production flow routes on the floor in Business and Build.
/// </summary>
public class WorkerAssignmentLinkVisuals : MonoBehaviour
{
    public static WorkerAssignmentLinkVisuals Instance { get; private set; }

    public GameModeManager modeManager;

    [Header("Grid route look")]
    public Color routeColor = new Color(0.12f, 0.65f, 0.95f, 0.38f);
    public Color startColor = new Color(0.2f, 1f, 0.35f, 0.95f);
    public Color stopColor = new Color(1f, 0.75f, 0.12f, 0.95f);
    public Color endColor = new Color(1f, 0.25f, 0.2f, 0.95f);
    public float lineWidth = 0.11f;
    public Color routeBackgroundColor = new Color(0.035f, 0.08f, 0.11f, 0.82f);
    [Min(0f)] public float routeBackgroundPadding = 0.09f;
    public float floorOffset = 0.08f;
    [Range(0.2f, 0.9f)] public float markerTileScale = 0.42f;
    [Range(0.1f, 0.5f)] public float arrowTileScale = 0.24f;

    [Header("Station assignment link")]
    [Tooltip("How high above the worker/station the assignment bridge runs.")]
    public float raiseHeight = 1.35f;

    readonly List<LineRenderer> lines = new List<LineRenderer>();
    readonly List<FlowConnectionHitTarget> flowConnectionHitTargets = new List<FlowConnectionHitTarget>();
    readonly HashSet<(Vector3, Vector3)> backgroundSegments = new HashSet<(Vector3, Vector3)>();
    readonly List<Transform> recipePreviewBadges = new List<Transform>();
    readonly List<Mesh> generatedMeshes = new List<Mesh>();
    readonly List<WorkerHoverHighlight> flowWorkerHighlights = new List<WorkerHoverHighlight>();
    readonly List<GameObject> movingObjects = new List<GameObject>();
    readonly List<(GameObject target, Vector3 position, Quaternion rotation)> movePreviewPoses
        = new List<(GameObject, Vector3, Quaternion)>();
    readonly List<RectInt> previewFootprints = new List<RectInt>();
    Material lineMaterial;
    Material markerCenterMaterial;
    Material arrowMaterial;
    Material startMaterial;
    Material stopMaterial;
    Material endMaterial;
    Texture2D circleTexture;
    Sprite circleSprite;
    Transform visualsRoot;
    Transform linesRoot;
    int activeLineCount;
    GameModeManager.Mode renderedMode = GameModeManager.Mode.Play;
    BuildPlacer buildPlacer;
    GridManager observedBuildGrid;
    bool buildRoutesDirty;
    bool billboardPoseCached;
    bool forceShowAllRecipePreviews;
    float nextRecipePreviewCompletionCheck;
    readonly HashSet<ProductionFlowPlan> completedPreviewFlows = new HashSet<ProductionFlowPlan>();
    Transform billboardCamera;
    TextMeshPro tutorialStartLabel;
    Vector3 billboardCameraPosition;
    Quaternion billboardCameraRotation;
    KitchenEmployee focusedWorker;
    StationNode focusedStation;
    ProductionFlowPlan focusedFlow;
    ProductionFlowPlan tutorialFlow;
    int tutorialFlowConnectionCount;
    bool tutorialFlowActive;

    sealed class FlowConnectionHitTarget
    {
        public ProductionFlowPlan flow;
        public GameObject from;
        public GameObject to;
        public Vector3[] points;
    }

    public static bool HasFocusedWorker => Instance != null && Instance.focusedWorker != null;
    public static ProductionFlowPlan FocusedFlow => Instance != null ? Instance.focusedFlow : null;
    public static bool AreAllRecipePreviewsForcedVisible => Instance != null
        && Instance.forceShowAllRecipePreviews;

    public static void ToggleRecipePreviewVisibility()
    {
        if (Instance == null) return;
        Instance.forceShowAllRecipePreviews = !Instance.forceShowAllRecipePreviews;
        if (!Instance.forceShowAllRecipePreviews)
            Instance.RefreshCompletedPreviewFlows();
        Instance.Refresh();
    }

    void Awake()
    {
        Instance = this;
        if (modeManager == null) modeManager = FindObjectOfType<GameModeManager>();
        EnsureRoot();
    }

    void OnDestroy()
    {
        ObserveBuildGrid(null);
        focusedFlow = null;
        RefreshFlowWorkerHighlights(false);
        if (Instance == this) Instance = null;
        DestroyMaterial(lineMaterial);
        DestroyMaterial(markerCenterMaterial);
        DestroyMaterial(arrowMaterial);
        DestroyMaterial(startMaterial);
        DestroyMaterial(stopMaterial);
        DestroyMaterial(endMaterial);
        if (circleSprite != null) Destroy(circleSprite);
        if (circleTexture != null) Destroy(circleTexture);
    }

    GameModeManager.Mode CurrentMode => modeManager != null
        ? modeManager.CurrentMode : GameModeManager.Mode.Play;

    void LateUpdate()
    {
        // BuildPlacer moves the real objects in Update. Read their final preview
        // poses here so route endpoints match the station on the same frame.
        GameModeManager.Mode mode = CurrentMode;
        ObserveBuildGrid(mode == GameModeManager.Mode.Build ? GridManager.Instance : null);
        if (mode == GameModeManager.Mode.Build)
        {
            UpdateMovePreview();
            if (mode != renderedMode || buildRoutesDirty)
                RebuildVisuals(mode);
            return;
        }

        bool trackingKitchenMove = mode == GameModeManager.Mode.Manage
            && MainHudTabs.IsKitchenWorkspaceOpen;
        if (trackingKitchenMove)
        {
            // In the unified Kitchen workspace, BuildPlacer moves stations while
            // the game remains in Manage mode. Refresh route geometry as the
            // station preview moves so the flow stays attached to it.
            UpdateMovePreview();
            if (mode != renderedMode || buildRoutesDirty)
                RebuildVisuals(mode);
        }
        else if (mode != renderedMode)
            RebuildVisuals(mode);
        if (mode != GameModeManager.Mode.Manage) return;

        if (Time.unscaledTime >= nextRecipePreviewCompletionCheck)
        {
            nextRecipePreviewCompletionCheck = Time.unscaledTime + 0.75f;
            if (RefreshCompletedPreviewFlows()) RebuildVisuals(mode);
        }

        Camera cam = Camera.main;
        if (cam == null) return;
        Transform cameraTransform = cam.transform;
        if (billboardPoseCached && billboardCamera == cameraTransform
            && (cameraTransform.position - billboardCameraPosition).sqrMagnitude < 0.0001f
            && Quaternion.Angle(cameraTransform.rotation, billboardCameraRotation) < 0.1f)
            return;
        FaceRecipePreviewsTowardCamera();
        OrientTutorialStartLabel(cameraTransform);
        billboardCamera = cameraTransform;
        billboardCameraPosition = cameraTransform.position;
        billboardCameraRotation = cameraTransform.rotation;
        billboardPoseCached = true;
    }

    void ObserveBuildGrid(GridManager grid)
    {
        if (ReferenceEquals(observedBuildGrid, grid)) return;
        if (observedBuildGrid != null) observedBuildGrid.GridChanged -= MarkBuildRoutesDirty;
        observedBuildGrid = grid;
        if (observedBuildGrid != null) observedBuildGrid.GridChanged += MarkBuildRoutesDirty;
        MarkBuildRoutesDirty();
    }

    void MarkBuildRoutesDirty() => buildRoutesDirty = true;

    void UpdateMovePreview()
    {
        if (buildPlacer == null) buildPlacer = FindFirstObjectByType<BuildPlacer>();
        if (buildPlacer != null) buildPlacer.CollectMovingObjects(movingObjects);
        else movingObjects.Clear();

        bool changed = movingObjects.Count != movePreviewPoses.Count;
        for (int i = 0; !changed && i < movingObjects.Count; i++)
        {
            GameObject target = movingObjects[i];
            var previous = movePreviewPoses[i];
            changed = target != previous.target || target.transform.position != previous.position
                || target.transform.rotation != previous.rotation;
        }
        if (!changed && !buildRoutesDirty) return;

        movePreviewPoses.Clear();
        previewFootprints.Clear();
        foreach (GameObject target in movingObjects)
        {
            Transform pose = target.transform;
            movePreviewPoses.Add((target, pose.position, pose.rotation));
            if (buildPlacer.TryGetMovePreviewFootprint(target, out RectInt footprint))
                previewFootprints.Add(footprint);
        }
        buildRoutesDirty = true;
    }

    public static void NotifyLinksChanged()
    {
        if (Instance != null)
            Instance.Refresh();
    }

    public static void SetFocusedWorker(KitchenEmployee worker)
    {
        if (Instance == null) return;
        // A flow selected in the Staff UI is persistent. World selections may
        // still open their own panels, but must not replace its grid route.
        if (Instance.focusedFlow != null)
        {
            Instance.focusedWorker = null;
            Instance.focusedStation = null;
            Instance.ApplyFocus();
            return;
        }
        Instance.focusedWorker = worker;
        Instance.focusedStation = null;
        Instance.ApplyFocus();
    }

    public static void SetFocusedStation(StationNode station)
    {
        if (Instance == null) return;
        Instance.focusedStation = station;
        Instance.focusedWorker = null;
        Instance.ApplyFocus();
    }

    public static void SetFocusedFlow(ProductionFlowPlan flow)
    {
        if (Instance == null) return;
        Instance.focusedFlow = flow;
        Instance.focusedWorker = null;
        Instance.focusedStation = null;
        Instance.ApplyFocus();
    }

    public static void ShowTutorialFlowProgress(ProductionFlowPlan flow, int revealedConnections)
    {
        if (Instance == null) return;
        Instance.tutorialFlow = flow;
        Instance.tutorialFlowConnectionCount = Mathf.Max(0, revealedConnections);
        Instance.tutorialFlowActive = flow != null;
        Instance.ApplyFocus();
    }

    public static void ClearTutorialFlowProgress()
    {
        if (Instance == null || !Instance.tutorialFlowActive) return;
        Instance.tutorialFlow = null;
        Instance.tutorialFlowConnectionCount = 0;
        Instance.tutorialFlowActive = false;
        Instance.ApplyFocus();
    }

    public static void ClearFocus()
    {
        if (Instance == null) return;
        Instance.focusedWorker = null;
        Instance.focusedStation = null;
        // Clicking empty space or clearing a world-object selection is only a
        // transient clear. Keep the explicitly selected flow pinned.
        if (Instance.focusedFlow != null)
        {
            Instance.ApplyFocus();
            return;
        }
        Instance.ApplyFocus();
    }

    /// <summary>Explicitly releases the flow selected by the flow UI.</summary>
    public static void ClearFocusedFlow()
    {
        if (Instance == null) return;
        Instance.focusedFlow = null;
        Instance.ApplyFocus();
    }

    public static bool IsWorkerAssociatedWithFocusedFlow(KitchenEmployee worker)
    {
        ProductionFlowPlan flow = FocusedFlow;
        return worker != null && flow != null && flow.workers != null && flow.workers.Contains(worker);
    }

    void ApplyFocus()
    {
        if (CurrentMode != GameModeManager.Mode.Build) Refresh();
    }

    public void Refresh()
    {
        GameModeManager.Mode mode = CurrentMode;
        if (mode == GameModeManager.Mode.Build || renderedMode == GameModeManager.Mode.Build)
        {
            // Coalesce layout and link changes until the placement input has run.
            MarkBuildRoutesDirty();
            return;
        }
        RebuildVisuals(mode);
    }

    void RebuildVisuals(GameModeManager.Mode mode)
    {
        renderedMode = mode;
        buildRoutesDirty = false;
        billboardPoseCached = false;
        RefreshFlowWorkerHighlights(mode == GameModeManager.Mode.Manage);
        EnsureRoot();
        ClearVisuals();

        if (mode == GameModeManager.Mode.Build)
        {
            DrawAllFlows(includeBusinessFocus: false);
            return;
        }
        if (mode != GameModeManager.Mode.Manage || !MainHudTabs.IsKitchenWorkspaceOpen)
        {
            movePreviewPoses.Clear();
            movingObjects.Clear();
            previewFootprints.Clear();
        }
        if (mode != GameModeManager.Mode.Manage) return;

        DrawAllStationPreviews();

        if (tutorialFlowActive && tutorialFlow != null)
        {
            DrawTutorialFlowProgress(tutorialFlow, tutorialFlowConnectionCount);
            return;
        }

        // A multi-selection shows the union of each selected station's direct
        // connections. A single highlighted station keeps the same focused view.
        if (TryDrawSelectedStationConnections())
            return;

        if (focusedStation != null)
        {
            var selected = new HashSet<GameObject> { focusedStation.gameObject };
            DrawStationConnections(selected);
            return;
        }

        if (focusedWorker != null)
        {
            DrawWorkerFlow(focusedWorker, routeColor, false);
            return;
        }

        DrawAllFlows(includeBusinessFocus: true);
    }

    bool RefreshCompletedPreviewFlows()
    {
        var completed = new HashSet<ProductionFlowPlan>();
        ProductionManager production = ProductionManager.Instance;
        CustomerOrderConfig config = production != null ? production.orderConfig : null;
        if (production != null && config != null && production.productionFlows != null)
            foreach (ProductionFlowPlan flow in production.productionFlows)
                if (IsFlowCompleteAndMeetingDemand(flow, production, config))
                    completed.Add(flow);

        if (completedPreviewFlows.SetEquals(completed)) return false;
        completedPreviewFlows.Clear();
        completedPreviewFlows.UnionWith(completed);
        return true;
    }

    static bool IsFlowCompleteAndMeetingDemand(ProductionFlowPlan flow,
        ProductionManager production, CustomerOrderConfig config)
    {
        if (!TryGetCompletedPickupOutputs(flow, out var outputItemsAtPickup))
            return false;

        foreach (ItemDefinition item in outputItemsAtPickup)
        {
            // The fries lesson checks the connections before workers or daily demand are set up.
            if (item == config.friesItem && OnboardingTutorial.HasCompletedFriesLineTutorial)
                continue;

            float requiredRate = config.GetCustomerDemandPerMinute(item);
            if (requiredRate <= 0f
                || production.GetPredictedOutputPerMinute(flow, item) + 0.01f < requiredRate)
                return false;
        }
        return true;
    }

    internal static bool HasCompletedPickupFlow(ProductionManager production, ItemDefinition item)
    {
        if (production?.productionFlows == null || item == null) return false;
        foreach (ProductionFlowPlan flow in production.productionFlows)
            if (TryGetCompletedPickupOutputs(flow, out var outputs) && outputs.Contains(item))
                return true;
        return false;
    }

    static bool TryGetCompletedPickupOutputs(ProductionFlowPlan flow, out HashSet<ItemDefinition> outputItemsAtPickup)
    {
        outputItemsAtPickup = null;
        if (flow?.stations == null || flow.stations.Count == 0) return false;
        flow.EnsureLegacyConnections();
        if (flow.connections == null || flow.connections.Count == 0) return false;

        var requiredInputs = new List<ItemDefinition>();
        outputItemsAtPickup = new HashSet<ItemDefinition>();
        bool foundPickup = false;
        foreach (GameObject station in flow.stations)
        {
            if (station == null) return false;
            if (station.GetComponent<HeatLampStation>() != null)
            {
                foundPickup = true;
                bool hasIncoming = false;
                foreach (ProductionFlowConnection edge in flow.connections)
                    if (edge != null && edge.to == station && edge.from != null)
                        hasIncoming = true;
                if (!hasIncoming) return false;
                continue;
            }
            if (station.GetComponent<Register>() != null) continue;

            ItemDefinition output = GetSelectedStationItem(station);
            if (output == null || !HasOutgoingConnection(flow, station)
                || !CanReachPickup(flow, station))
                return false;

            GetRequiredStationInputs(station, requiredInputs);
            foreach (ItemDefinition input in requiredInputs)
                if (!HasIncomingItemConnection(flow, station, input))
                    return false;
            requiredInputs.Clear();
        }

        foreach (ProductionFlowConnection edge in flow.connections)
        {
            if (edge == null || edge.from == null || edge.to == null
                || edge.to.GetComponent<HeatLampStation>() == null)
                continue;
            ItemDefinition output = GetSelectedStationItem(edge.from);
            if (output != null) outputItemsAtPickup.Add(output);
        }
        return foundPickup && outputItemsAtPickup.Count > 0;
    }

    static bool HasOutgoingConnection(ProductionFlowPlan flow, GameObject station)
    {
        if (flow?.connections == null || station == null) return false;
        foreach (ProductionFlowConnection edge in flow.connections)
            if (edge != null && edge.from == station && edge.to != null) return true;
        return false;
    }

    static bool HasIncomingItemConnection(ProductionFlowPlan flow, GameObject station,
        ItemDefinition item)
    {
        if (flow?.connections == null || station == null || item == null) return false;
        foreach (ProductionFlowConnection edge in flow.connections)
            if (edge != null && edge.to == station && edge.from != null
                && GetSelectedStationItem(edge.from) == item)
                return true;
        return false;
    }

    static bool CanReachPickup(ProductionFlowPlan flow, GameObject start)
    {
        if (flow?.connections == null || start == null) return false;
        var pending = new Queue<GameObject>();
        var visited = new HashSet<GameObject> { start };
        pending.Enqueue(start);
        while (pending.Count > 0)
        {
            GameObject current = pending.Dequeue();
            foreach (ProductionFlowConnection edge in flow.connections)
            {
                if (edge == null || edge.from != current || edge.to == null) continue;
                if (edge.to.GetComponent<HeatLampStation>() != null) return true;
                if (visited.Add(edge.to)) pending.Enqueue(edge.to);
            }
        }
        return false;
    }

    static void GetRequiredStationInputs(GameObject station, List<ItemDefinition> inputs)
    {
        if (station == null || inputs == null) return;
        inputs.Clear();
        GrillStation grill = station.GetComponent<GrillStation>();
        if (grill != null)
        {
            AddUniqueItem(inputs, grill.GetSelectedInput());
            AddUniqueItem(inputs, grill.GetSelectedSecondaryInput());
            return;
        }
        FryerStation fryer = station.GetComponent<FryerStation>();
        if (fryer != null)
        {
            AddUniqueItem(inputs, fryer.GetSelectedInput());
            return;
        }
        CuttingStation cutting = station.GetComponent<CuttingStation>();
        if (cutting != null)
        {
            AddUniqueItem(inputs, cutting.GetSelectedRecipe()?.input);
            return;
        }
        AssemblyStation assembly = station.GetComponent<AssemblyStation>();
        if (assembly == null) return;
        AssemblyRecipeDefinition recipe = assembly.GetSelectedRecipe();
        if (recipe == null) return;
        if (recipe.RequiresProcessedInput) AddUniqueItem(inputs, recipe.processedInput);
        AddUniqueItem(inputs, recipe.pantryInput);
        if (assembly.IsMk2) AddUniqueItem(inputs, recipe.thirdInput);
    }

    static void AddUniqueItem(List<ItemDefinition> items, ItemDefinition item)
    {
        if (item != null && !items.Contains(item)) items.Add(item);
    }

    bool IsPreviewHiddenByCompletedFlow(GameObject station, ItemDefinition item, bool isInput)
    {
        if (forceShowAllRecipePreviews) return false;
        ProductionManager production = ProductionManager.Instance;
        if (production?.productionFlows == null || station == null || item == null) return false;

        bool foundOwner = false;
        if (isInput && station.GetComponent<HeatLampStation>() != null)
        {
            foreach (ProductionFlowPlan flow in production.productionFlows)
            {
                if (flow == null) continue;
                flow.EnsureLegacyConnections();
                if (flow.connections == null) continue;
                foreach (ProductionFlowConnection edge in flow.connections)
                {
                    if (edge == null || edge.to != station || edge.from == null
                        || GetSelectedStationItem(edge.from) != item)
                        continue;
                    foundOwner = true;
                    if (!completedPreviewFlows.Contains(flow)) return false;
                }
            }
            return foundOwner;
        }

        foreach (ProductionFlowPlan flow in production.productionFlows)
        {
            if (flow == null || flow.stations == null || !flow.stations.Contains(station)) continue;
            foundOwner = true;
            if (!completedPreviewFlows.Contains(flow)) return false;
        }
        return foundOwner;
    }

    bool IsPreviewInIncompleteFlow(GameObject station, ItemDefinition item, bool isInput)
    {
        ProductionManager production = ProductionManager.Instance;
        if (production?.productionFlows == null || station == null || item == null) return false;

        if (isInput && station.GetComponent<HeatLampStation>() != null)
        {
            foreach (ProductionFlowPlan flow in production.productionFlows)
            {
                if (flow == null) continue;
                flow.EnsureLegacyConnections();
                if (flow.connections == null) continue;
                foreach (ProductionFlowConnection edge in flow.connections)
                    if (edge != null && edge.to == station && edge.from != null
                        && GetSelectedStationItem(edge.from) == item
                        && !completedPreviewFlows.Contains(flow))
                        return true;
            }
            return false;
        }

        foreach (ProductionFlowPlan flow in production.productionFlows)
            if (flow != null && flow.stations != null && flow.stations.Contains(station)
                && !completedPreviewFlows.Contains(flow))
                return true;
        return false;
    }

    void DrawAllFlows(bool includeBusinessFocus)
    {
        ProductionManager production = ProductionManager.Instance;
        bool focusedFlowDrawn = false;
        if (production != null && production.productionFlows != null)
        {
            foreach (ProductionFlowPlan flow in production.productionFlows)
            {
                if (flow == null) continue;
                bool focused = includeBusinessFocus && flow == focusedFlow;
                DrawDraftFlow(flow, focused);
                focusedFlowDrawn |= focused;
            }
        }

        // A new flow being captured is not added to the production list until
        // it is finished, but its route should still appear while editing.
        if (includeBusinessFocus && focusedFlow != null && !focusedFlowDrawn)
            DrawDraftFlow(focusedFlow, true);
    }

    bool TryDrawSelectedStationConnections()
    {
        if (buildPlacer == null)
            buildPlacer = FindFirstObjectByType<BuildPlacer>(FindObjectsInactive.Include);
        if (buildPlacer == null || buildPlacer.SelectedStationCount < 2)
            return false;

        var selectedStations = new HashSet<GameObject>();
        IReadOnlyList<GameObject> selectedObjects = buildPlacer.SelectedObjects;
        for (int i = 0; i < selectedObjects.Count; i++)
        {
            GameObject selected = selectedObjects[i];
            if (selected == null) continue;
            StationNode station = selected.GetComponent<StationNode>()
                ?? selected.GetComponentInChildren<StationNode>(true);
            if (station != null) selectedStations.Add(station.gameObject);
        }

        if (selectedStations.Count < 2)
            return false;
        DrawStationConnections(selectedStations);
        return true;
    }

    void DrawStationConnections(HashSet<GameObject> selectedStations)
    {
        GridManager grid = GridManager.Instance;
        ProductionManager production = ProductionManager.Instance;
        if (grid == null || selectedStations == null || selectedStations.Count == 0
            || production == null
            || production.productionFlows == null)
            return;

        var markedStations = new HashSet<GameObject>();
        for (int flowIndex = 0; flowIndex < production.productionFlows.Count; flowIndex++)
        {
            ProductionFlowPlan flow = production.productionFlows[flowIndex];
            if (flow == null) continue;
            flow.EnsureLegacyConnections();
            if (flow.connections == null) continue;

            var incoming = new HashSet<GameObject>();
            var outgoing = new HashSet<GameObject>();
            var connectedStationsInFlow = new HashSet<GameObject>();
            var routeSegmentsInFlow = new HashSet<(Vector3, Vector3)>();
            var incomingCount = new Dictionary<GameObject, int>();
            var outgoingCount = new Dictionary<GameObject, int>();
            foreach (ProductionFlowConnection connection in flow.connections)
            {
                if (connection == null || connection.from == null || connection.to == null) continue;
                outgoing.Add(connection.from);
                incoming.Add(connection.to);
                outgoingCount[connection.from] = outgoingCount.TryGetValue(connection.from,
                    out int outCount) ? outCount + 1 : 1;
                incomingCount[connection.to] = incomingCount.TryGetValue(connection.to,
                    out int inCount) ? inCount + 1 : 1;
            }

            for (int edgeIndex = 0; edgeIndex < flow.connections.Count; edgeIndex++)
            {
                ProductionFlowConnection connection = flow.connections[edgeIndex];
                if (connection == null || connection.from == null || connection.to == null
                    || (!selectedStations.Contains(connection.from)
                        && !selectedStations.Contains(connection.to)))
                    continue;

                if (markedStations.Add(connection.from))
                    CreateStationConnectionMarker(connection.from, grid, incoming, outgoing,
                        incomingCount, outgoingCount);
                if (connectedStationsInFlow.Add(connection.from))
                    CreateStationNodeConnector(connection.from, grid,
                        routeColor, "Selected_" + flowIndex);
                if (markedStations.Add(connection.to))
                    CreateStationConnectionMarker(connection.to, grid, incoming, outgoing,
                        incomingCount, outgoingCount);
                if (connectedStationsInFlow.Add(connection.to))
                    CreateStationNodeConnector(connection.to, grid,
                        routeColor, "Selected_" + flowIndex);

                Vector3 from = grid.GetCellCenter(
                    KitchenEmployee.GetInteractionPosition(connection.from));
                Vector3 to = grid.GetCellCenter(
                    KitchenEmployee.GetInteractionPosition(connection.to));
                var points = new List<Vector3>();
                AppendGridLeg(points, grid, from, to);
                if (points.Count < 2) continue;
                RegisterFlowConnectionHitTarget(flow, connection, points);

                Color sourceColor = GetFlowNodeColor(connection.from, incoming, outgoing);
                CreateUniqueFlowRoute(points,
                    (string.IsNullOrEmpty(flow.flowName) ? "Flow" : flow.flowName)
                    + "_Station_Connection_" + flowIndex + "_" + edgeIndex,
                    routeSegmentsInFlow, true, sourceColor);
            }
        }
    }

    Color GetFlowNodeColor(GameObject station, HashSet<GameObject> incoming,
        HashSet<GameObject> outgoing)
    {
        if (station == null || !incoming.Contains(station)) return startColor;
        return outgoing.Contains(station) ? stopColor : endColor;
    }

    void CreateStationConnectionMarker(GameObject station, GridManager grid,
        HashSet<GameObject> incoming, HashSet<GameObject> outgoing,
        Dictionary<GameObject, int> incomingCount, Dictionary<GameObject, int> outgoingCount)
    {
        Vector3 position = grid.GetCellCenter(KitchenEmployee.GetInteractionPosition(station));
        position.y = grid.Origin.y + floorOffset;
        bool root = !incoming.Contains(station);
        bool end = !outgoing.Contains(station);
        bool split = outgoingCount.TryGetValue(station, out int branches) && branches > 1;
        bool merge = incomingCount.TryGetValue(station, out int sources) && sources > 1;
        string role = root ? "START" : end ? "END" : split ? "SPLIT" : merge ? "MERGE" : "STOP";
        Color color = root ? startColor : end ? endColor : stopColor;
        CreateMarker(position, role, GetDisplayName(station), color, grid.cellSize);
    }

    void RefreshFlowWorkerHighlights(bool show)
    {
        for (int i = 0; i < flowWorkerHighlights.Count; i++)
            if (flowWorkerHighlights[i] != null)
                flowWorkerHighlights[i].SetFlowHighlighted(false);
        flowWorkerHighlights.Clear();

        if (!show || focusedFlow?.workers == null) return;
        foreach (KitchenEmployee worker in focusedFlow.workers)
        {
            if (worker == null) continue;
            WorkerHoverHighlight highlight = WorkerHoverHighlight.EnsureOn(worker);
            if (highlight == null || flowWorkerHighlights.Contains(highlight)) continue;
            highlight.SetFlowHighlighted(true);
            flowWorkerHighlights.Add(highlight);
        }
    }

    void DrawDraftFlow(ProductionFlowPlan flow, bool showMarkers)
    {
        GridManager grid = GridManager.Instance;
        if (grid == null || flow == null || flow.stations == null || flow.stations.Count == 0)
            return;

        flow.EnsureLegacyConnections();
        var incoming = new HashSet<GameObject>();
        var outgoing = new HashSet<GameObject>();
        var incomingCount = new Dictionary<GameObject, int>();
        var outgoingCount = new Dictionary<GameObject, int>();
        foreach (ProductionFlowConnection connection in flow.connections)
        {
            if (connection == null || connection.from == null || connection.to == null) continue;
            outgoing.Add(connection.from);
            incoming.Add(connection.to);
            outgoingCount[connection.from] = outgoingCount.TryGetValue(connection.from, out int outCount)
                ? outCount + 1 : 1;
            incomingCount[connection.to] = incomingCount.TryGetValue(connection.to, out int inCount)
                ? inCount + 1 : 1;
        }

        var connectedStationsInFlow = new HashSet<GameObject>();
        for (int i = 0; i < flow.stations.Count; i++)
        {
            GameObject station = flow.stations[i];
            if (station == null || !connectedStationsInFlow.Add(station)) continue;

            // Route markers sit at the same tile center the workers use. Using
            // the model's interaction point here left short diagonal stubs at
            // the start and end of otherwise grid-aligned routes.
            Vector3 position = grid.GetCellCenter(KitchenEmployee.GetInteractionPosition(station));
            position.y = grid.Origin.y + floorOffset;
            bool root = !incoming.Contains(station);
            bool end = !outgoing.Contains(station);
            Color color = root ? startColor : end ? endColor : stopColor;
            bool split = outgoingCount.TryGetValue(station, out int branches) && branches > 1;
            bool merge = incomingCount.TryGetValue(station, out int sources) && sources > 1;
            string role = root ? "START" : end ? "END" : split ? "SPLIT" : merge ? "MERGE" : "STOP";
            if (showMarkers)
                CreateMarker(position, role, GetDisplayName(station), color, grid.cellSize);
            CreateStationNodeConnector(station, grid, routeColor, "Draft_" + flow.GetHashCode());
        }

        var routeSegmentsInFlow = new HashSet<(Vector3, Vector3)>();
        int edgeIndex = 0;
        foreach (ProductionFlowConnection connection in flow.connections)
        {
            if (connection == null || connection.from == null || connection.to == null) continue;
            var points = new List<Vector3>();
            Vector3 from = grid.GetCellCenter(KitchenEmployee.GetInteractionPosition(connection.from));
            Vector3 to = grid.GetCellCenter(KitchenEmployee.GetInteractionPosition(connection.to));
            AppendGridLeg(points, grid, from, to);
            if (points.Count < 2) continue;
            RegisterFlowConnectionHitTarget(flow, connection, points);
            Color sourceColor = GetFlowNodeColor(connection.from, incoming, outgoing);
            CreateUniqueFlowRoute(points,
                (string.IsNullOrEmpty(flow.flowName) ? "Flow" : flow.flowName)
                + "_Branch_" + edgeIndex, routeSegmentsInFlow, showMarkers, sourceColor);
            edgeIndex++;
        }
    }

    void DrawTutorialFlowProgress(ProductionFlowPlan source, int revealedConnections)
    {
        if (source == null) return;
        source.EnsureLegacyConnections();
        if (source.stations == null || source.stations.Count == 0) return;

        int revealedCount = Mathf.Clamp(revealedConnections, 0,
            source.connections != null ? source.connections.Count : 0);
        var revealedStations = new HashSet<GameObject>();
        var revealedEdges = new List<ProductionFlowConnection>();
        if (source.connections != null)
            for (int i = 0; i < revealedCount; i++)
            {
                ProductionFlowConnection connection = source.connections[i];
                if (connection == null || connection.from == null || connection.to == null) continue;
                revealedEdges.Add(connection);
                revealedStations.Add(connection.from);
                revealedStations.Add(connection.to);
            }
        GameObject startStation = source.stations.Find(station => station != null);
        if (revealedStations.Count == 0 && startStation != null)
            revealedStations.Add(startStation);

        var visibleStations = new List<GameObject>();
        foreach (GameObject station in source.stations)
            if (station != null && revealedStations.Contains(station))
                visibleStations.Add(station);

        ProductionFlowPlan preview = new ProductionFlowPlan
        {
            flowName = source.flowName,
            graphInitialized = true,
            stations = visibleStations,
            connections = revealedEdges
        };
        DrawDraftFlow(preview, true);
        if (revealedCount == 0 && startStation != null && GridManager.Instance is GridManager grid)
            CreateTutorialStartLabel(startStation, grid);
    }

    void CreateTutorialStartLabel(GameObject station, GridManager grid)
    {
        Vector3 tile = grid.GetCellCenter(KitchenEmployee.GetInteractionPosition(station));
        Vector3 outward = Vector3.ProjectOnPlane(tile - station.transform.position, Vector3.up).normalized;
        Vector3 position = tile + outward * (grid.cellSize * 0.55f);
        position.y = grid.Origin.y + floorOffset + 0.07f;

        var label = new GameObject("TutorialFlowStartLabel", typeof(RectTransform), typeof(TextMeshPro));
        tutorialStartLabel = label.GetComponent<TextMeshPro>();
        tutorialStartLabel.rectTransform.SetParent(visualsRoot, false);
        tutorialStartLabel.rectTransform.position = position;
        tutorialStartLabel.rectTransform.sizeDelta = new Vector2(1.35f, 0.45f) * grid.cellSize;
        tutorialStartLabel.text = "START";
        tutorialStartLabel.alignment = TextAlignmentOptions.Center;
        tutorialStartLabel.fontStyle = FontStyles.Bold;
        tutorialStartLabel.fontSize = 3f * grid.cellSize;
        tutorialStartLabel.textWrappingMode = TextWrappingModes.NoWrap;
        tutorialStartLabel.outlineColor = new Color32(0, 0, 0, 255);
        tutorialStartLabel.outlineWidth = 0.22f;
        OrientTutorialStartLabel(Camera.main != null ? Camera.main.transform : null);
    }

    void OrientTutorialStartLabel(Transform cameraTransform)
    {
        if (tutorialStartLabel == null) return;
        Vector3 upright = cameraTransform != null
            ? Vector3.ProjectOnPlane(cameraTransform.up, Vector3.up) : Vector3.forward;
        if (upright.sqrMagnitude < 0.001f)
            upright = Vector3.forward;
        tutorialStartLabel.transform.rotation = Quaternion.LookRotation(Vector3.down, upright);
    }

    static bool IsLastNonNullStation(ProductionFlowPlan flow, int index)
    {
        for (int i = index + 1; i < flow.stations.Count; i++)
            if (flow.stations[i] != null) return false;
        return true;
    }

    void DrawWorkerFlow(KitchenEmployee worker, Color workerColor, bool showOwner)
    {
        GridManager grid = worker.grid != null ? worker.grid : GridManager.Instance;
        if (grid == null || worker.operatedStations == null || worker.operatedStations.Count == 0)
            return;

        List<List<GameObject>> chains = BuildFlowChains(worker);
        int pathIndex = 0;
        for (int chainIndex = 0; chainIndex < chains.Count; chainIndex++)
        {
            List<GameObject> chain = chains[chainIndex];
            if (chain.Count == 0) continue;

            for (int i = 0; i < chain.Count; i++)
            {
                Vector3 stopPosition = grid.GetCellCenter(KitchenEmployee.GetInteractionPosition(chain[i]));
                stopPosition.y = grid.Origin.y + floorOffset;

                bool isStart = i == 0;
                bool isEnd = i == chain.Count - 1;
                StationNode stopNode = StationNode.EnsureOn(chain[i]);
                bool isHandoff = isEnd && stopNode != null && stopNode.IsWorkStation && !stopNode.IsWorkerAssigned(worker);
                string role = isHandoff ? "HANDOFF" : isStart && isEnd ? "START / END" : isStart ? "START" : isEnd ? "END" : "STOP " + i;
                Color markerColor = isStart ? startColor : isEnd ? endColor : stopColor;
                string owner = showOwner ? worker.employeeName + "\n" : "";
                CreateMarker(stopPosition, role, owner + GetDisplayName(chain[i]), markerColor, grid.cellSize);
                CreateStationNodeConnector(chain[i], grid, routeColor,
                    "Worker_" + worker.GetInstanceID() + "_" + chainIndex + "_" + i);

                if (i == 0) continue;
                Vector3 previous = grid.GetCellCenter(KitchenEmployee.GetInteractionPosition(chain[i - 1]));
                var edgePoints = new List<Vector3>();
                AppendGridLeg(edgePoints, grid, previous, stopPosition);
                if (edgePoints.Count >= 2)
                {
                    Color sourceColor = i == 1 ? startColor : stopColor;
                    CreateGridLine(edgePoints,
                        worker.employeeName + "_Flow_" + pathIndex++, workerColor, true,
                        sourceColor);
                }
            }
        }
    }

    static List<List<GameObject>> BuildFlowChains(KitchenEmployee worker)
    {
        var chains = new List<List<GameObject>>();
        ProductionFlowPlan flow = ProductionManager.Instance != null
            ? ProductionManager.Instance.GetFlowForWorker(worker) : null;
        if (flow != null)
        {
            flow.EnsureLegacyConnections();
            var assigned = new HashSet<GameObject>();
            foreach (GameObject station in worker.operatedStations)
                if (station != null) assigned.Add(station);

            var incomingAssigned = new HashSet<GameObject>();
            foreach (ProductionFlowConnection connection in flow.connections)
                if (connection != null && assigned.Contains(connection.from) && assigned.Contains(connection.to))
                    incomingAssigned.Add(connection.to);

            foreach (GameObject station in worker.operatedStations)
                if (station != null && !incomingAssigned.Contains(station))
                    AddWorkerGraphPaths(flow, worker, station, new List<GameObject>(), chains);

            if (chains.Count > 0) return chains;
        }

        List<GameObject> route = WorkflowAnalysis.GetOrderedRoute(worker);
        if (route.Count > 0)
            chains.Add(route);
        return chains;
    }

    static void AddWorkerGraphPaths(ProductionFlowPlan flow, KitchenEmployee worker, GameObject current,
        List<GameObject> prefix, List<List<GameObject>> chains)
    {
        if (current == null || prefix.Contains(current)) return;
        var path = new List<GameObject>(prefix) { current };
        List<GameObject> outgoing = flow.GetOutgoing(current);
        bool extended = false;
        foreach (GameObject next in outgoing)
        {
            if (next == null) continue;
            bool workerOwnsNext = worker.IsAssignedTo(next);
            if (workerOwnsNext)
            {
                AddWorkerGraphPaths(flow, worker, next, path, chains);
                extended = true;
            }
            else
            {
                var handoff = new List<GameObject>(path) { next };
                chains.Add(handoff);
                extended = true;
            }
        }
        if (!extended)
            chains.Add(path);
    }

    void AppendGridLeg(List<Vector3> points, GridManager grid, Vector3 from, Vector3 to)
    {
        // Route vertices are always snapped to tile centers. GridManager uses
        // four-neighbor pathfinding, so each segment is straight or a 90-degree turn.
        from = grid.GetCellCenter(from);
        to = grid.GetCellCenter(to);
        from.y = grid.Origin.y + floorOffset;
        to.y = grid.Origin.y + floorOffset;
        AddPointIfDistinct(points, from);

        List<Vector3> path = previewFootprints.Count > 0
            ? grid.GetPreviewPath(from, to, previewFootprints)
            : grid.GetPath(from, to);
        if (path != null && path.Count > 0)
        {
            for (int i = 0; i < path.Count; i++)
            {
                Vector3 point = path[i];
                point.y = grid.Origin.y + floorOffset;
                AddPointIfDistinct(points, point);
            }
        }
        else if (previewFootprints.Count == 0)
        {
            // Fallback: Manhattan corridor so the draft still shows if pathing fails mid-capture.
            Vector3 mid = new Vector3(to.x, from.y, from.z);
            AddPointIfDistinct(points, mid);
        }
        else
        {
            // A preview that cuts off access should not show a shortcut through it.
            return;
        }

        AddPointIfDistinct(points, to);
    }

    static void AddPointIfDistinct(List<Vector3> points, Vector3 point)
    {
        if (points.Count == 0 || Vector3.SqrMagnitude(points[points.Count - 1] - point) > 0.001f)
            points.Add(point);
    }

    void CreateGridLine(List<Vector3> points, string routeName, Color color,
        bool showDirection = true, Color? directionColor = null)
    {
        CreateRouteBackground(points, routeName);

        LineRenderer lr = GetRouteLine(routeName);
        ConfigureLine(lr, points, lineWidth, GetLineMaterial(), color);
        lr.sortingOrder = 3;

        if (showDirection)
            CreateDirectionArrow(points, routeName + "_Direction", directionColor ?? color);
    }

    // The dark backing belongs to the grid route, not to an individual flow.
    // Draw it once per edge so only the colored layers change at overlaps.
    void CreateRouteBackground(List<Vector3> points, string routeName)
    {
        if (routeBackgroundColor.a <= 0f || routeBackgroundPadding <= 0f)
            return;

        var run = new List<Vector3>();
        int runIndex = 0;
        for (int i = 1; i < points.Count; i++)
        {
            Vector3 from = points[i - 1];
            Vector3 to = points[i];
            if (from == to) continue;
            var segment = from.x < to.x || (from.x == to.x && from.z <= to.z)
                ? (from, to) : (to, from);
            if (!backgroundSegments.Add(segment))
            {
                if (run.Count >= 2)
                    DrawBackgroundRun(run, routeName, runIndex++);
                run.Clear();
                continue;
            }

            if (run.Count == 0)
                run.Add(from);
            else if (run[run.Count - 1] != from)
            {
                DrawBackgroundRun(run, routeName, runIndex++);
                run.Clear();
                run.Add(from);
            }
            run.Add(to);
        }

        if (run.Count >= 2)
            DrawBackgroundRun(run, routeName, runIndex);
    }

    void DrawBackgroundRun(List<Vector3> points, string routeName, int runIndex)
    {
        var backgroundPoints = new List<Vector3>(points.Count);
        for (int i = 0; i < points.Count; i++)
            backgroundPoints.Add(points[i] - Vector3.up * 0.005f);

        LineRenderer line = GetRouteLine(routeName + "_Background_" + runIndex);
        ConfigureLine(line, backgroundPoints, lineWidth + routeBackgroundPadding,
            GetLineMaterial(), routeBackgroundColor);
        line.sortingOrder = 2;
    }

    // Each flow draws a shared grid edge once. Separate flows still draw their
    // own translucent copy, so the edge becomes darker where flows overlap.
    void CreateUniqueFlowRoute(List<Vector3> points, string routeName,
        HashSet<(Vector3, Vector3)> seenSegments, bool showDirection, Color directionColor)
    {
        var run = new List<Vector3>();
        int runIndex = 0;
        for (int i = 1; i < points.Count; i++)
        {
            Vector3 from = points[i - 1];
            Vector3 to = points[i];
            if (from == to) continue;
            var segment = from.x < to.x || (from.x == to.x && from.z <= to.z)
                ? (from, to) : (to, from);
            if (!seenSegments.Add(segment))
            {
                if (run.Count >= 2)
                    CreateGridLine(run, routeName + "_Part_" + runIndex++, routeColor, false);
                run.Clear();
                continue;
            }

            if (run.Count == 0)
                run.Add(from);
            else if (run[run.Count - 1] != from)
            {
                CreateGridLine(run, routeName + "_Part_" + runIndex++, routeColor, false);
                run.Clear();
                run.Add(from);
            }
            run.Add(to);
        }

        if (run.Count >= 2)
            CreateGridLine(run, routeName + "_Part_" + runIndex, routeColor, false);
        if (showDirection)
            CreateDirectionArrow(points, routeName + "_Direction", directionColor);
    }

    static void ConfigureLine(LineRenderer line, List<Vector3> points, float width,
        Material material, Color color)
    {
        line.useWorldSpace = true;
        line.positionCount = points.Count;
        line.SetPositions(points.ToArray());
        line.startWidth = width;
        line.endWidth = width;
        line.numCapVertices = 6;
        line.numCornerVertices = 6;
        line.sharedMaterial = material;
        line.startColor = color;
        line.endColor = color;
        line.textureMode = LineTextureMode.Stretch;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        line.sortingOrder = 3;
    }

    void CreateDirectionArrow(List<Vector3> points, string arrowName, Color color)
    {
        if (points == null || points.Count < 2) return;

        float cellSize = GridManager.Instance != null ? GridManager.Instance.cellSize : 1f;
        if (TryGetFirstSegmentDirection(points, out Vector3 direction))
            CreateDirectionArrowAtNode(points[0], direction, arrowName, color, cellSize);
    }

    void CreateDirectionArrowAtNode(Vector3 nodePosition, Vector3 direction,
        string arrowName, Color color, float cellSize)
    {
        if (direction.sqrMagnitude < 0.0001f) return;

        direction.y = 0f;
        direction.Normalize();
        Vector3 position = nodePosition + direction * (cellSize * 0.2f)
            + Vector3.up * 0.025f;
        CreateArrowMesh(arrowName,
            position + Vector3.up * 0.002f, direction,
            cellSize * arrowTileScale * 1.25f, GetArrowMaterial(), color);
    }

    static bool TryGetFirstSegmentDirection(List<Vector3> points, out Vector3 direction)
    {
        direction = Vector3.zero;
        if (points == null || points.Count < 2) return false;

        for (int i = 1; i < points.Count; i++)
        {
            direction = points[i] - points[i - 1];
            direction.y = 0f;
            if (direction.sqrMagnitude <= 0.0001f) continue;
            direction.Normalize();
            return true;
        }

        return false;
    }

    void CreateArrowMesh(string objectName, Vector3 position, Vector3 direction, float size,
        Material material, Color color)
    {
        var arrow = new GameObject(objectName, typeof(MeshFilter), typeof(MeshRenderer));
        arrow.transform.SetParent(visualsRoot, false);
        arrow.transform.position = position;
        arrow.transform.rotation = Quaternion.LookRotation(direction, Vector3.up);

        var mesh = new Mesh { name = objectName + "Mesh" };
        mesh.vertices = new[]
        {
            new Vector3(0f, 0f, size * 0.62f),
            new Vector3(-size * 0.48f, 0f, -size * 0.42f),
            new Vector3(size * 0.48f, 0f, -size * 0.42f)
        };
        // The arrow lies flat on the floor. Reverse the winding so its front
        // face points upward and remains visible from the player's camera.
        mesh.triangles = new[] { 0, 2, 1 };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        generatedMeshes.Add(mesh);
        arrow.GetComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = arrow.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        var colorBlock = new MaterialPropertyBlock();
        colorBlock.SetColor("_Color", color);
        colorBlock.SetColor("_BaseColor", color);
        renderer.SetPropertyBlock(colorBlock);
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.sortingOrder = 15;
    }

    void CreateMarker(Vector3 position, string role, string stationName, Color color, float cellSize)
    {
        var marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        marker.name = "FlowMarker_" + role + "_" + stationName.Replace("\n", "_");
        marker.transform.SetParent(visualsRoot, true);
        marker.transform.position = position + Vector3.up * 0.035f;
        float diameter = Mathf.Max(0.18f, cellSize * markerTileScale);
        marker.transform.localScale = new Vector3(diameter, 0.018f, diameter);
        var collider = marker.GetComponent<Collider>();
        if (collider != null) Destroy(collider);
        var renderer = marker.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.sharedMaterial = GetMarkerMaterial(color);
            renderer.sortingOrder = 20;
        }

        var center = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        center.name = "Center";
        center.transform.SetParent(marker.transform, false);
        center.transform.localPosition = new Vector3(0f, 0.58f, 0f);
        center.transform.localScale = new Vector3(0.58f, 0.35f, 0.58f);
        var centerCollider = center.GetComponent<Collider>();
        if (centerCollider != null) Destroy(centerCollider);
        var centerRenderer = center.GetComponent<Renderer>();
        if (centerRenderer != null)
        {
            centerRenderer.sharedMaterial = GetMarkerCenterMaterial();
            centerRenderer.sortingOrder = 21;
        }

    }

    void CreateStationNodeConnector(GameObject station, GridManager grid, Color color,
        string context)
    {
        if (station == null || grid == null) return;

        Vector3 flowNode = grid.GetCellCenter(KitchenEmployee.GetInteractionPosition(station));
        Vector3 placedTile = GetNearestPlacedTileCenter(station, grid, flowNode);
        placedTile.y = flowNode.y = grid.Origin.y + floorOffset;
        if ((flowNode - placedTile).sqrMagnitude < 0.001f) return;

        var points = new List<Vector3>(3) { placedTile };
        if (!Mathf.Approximately(placedTile.x, flowNode.x)
            && !Mathf.Approximately(placedTile.z, flowNode.z))
            points.Add(new Vector3(flowNode.x, placedTile.y, placedTile.z));
        points.Add(flowNode);

        CreateGridLine(points, "Station_Node_Connector_" + context + "_"
            + station.GetInstanceID(), color, showDirection: false);
    }

    public static Vector3 GetNearestPlacedTileCenter(GameObject station, GridManager grid,
        Vector3 flowNode)
    {
        BuildFootprint footprint = station.GetComponent<BuildFootprint>();
        PlacedBuildItem placedItem = station.GetComponent<PlacedBuildItem>();
        int sizeX = footprint != null ? Mathf.Max(1, footprint.sizeX)
            : placedItem != null && placedItem.itemDefinition != null
                ? Mathf.Max(1, placedItem.itemDefinition.footprintX) : 1;
        int sizeY = footprint != null ? Mathf.Max(1, footprint.sizeY)
            : placedItem != null && placedItem.itemDefinition != null
                ? Mathf.Max(1, placedItem.itemDefinition.footprintY) : 1;
        int yaw = Mathf.RoundToInt(station.transform.eulerAngles.y / 90f) & 3;
        if (yaw == 1 || yaw == 3)
        {
            int swap = sizeX;
            sizeX = sizeY;
            sizeY = swap;
        }

        if (grid.TryGetFootprintOriginFromCenter(station.transform.position,
                sizeX, sizeY, out int originX, out int originY))
        {
            Vector3 nearest = grid.CellToWorld(originX, originY);
            float nearestDistance = float.MaxValue;
            for (int x = originX; x < originX + sizeX; x++)
            for (int y = originY; y < originY + sizeY; y++)
            {
                Vector3 candidate = grid.CellToWorld(x, y);
                float distance = (candidate - flowNode).sqrMagnitude;
                if (distance >= nearestDistance) continue;
                nearest = candidate;
                nearestDistance = distance;
            }
            return nearest;
        }

        return grid.GetCellCenter(station.transform.position);
    }

    Material GetMarkerMaterial(Color color)
    {
        if (Approximately(color, startColor))
            return startMaterial != null ? startMaterial : startMaterial = CreateMaterial(startColor);
        if (Approximately(color, endColor))
            return endMaterial != null ? endMaterial : endMaterial = CreateMaterial(endColor);
        return stopMaterial != null ? stopMaterial : stopMaterial = CreateMaterial(stopColor);
    }

    void CreateAssignmentLink(GameObject fromWorker, GameObject toStation)
    {
        Vector3 a = GetAnchor(fromWorker);
        Vector3 b = GetAnchor(toStation);
        float bridgeY = Mathf.Max(a.y, b.y) + raiseHeight;

        var points = new List<Vector3>
        {
            a,
            new Vector3(a.x, bridgeY, a.z),
            new Vector3(b.x, bridgeY, b.z),
            b
        };
        CreateGridLine(points, "WorkerLink_" + fromWorker.name + "_to_" + toStation.name, routeColor, false);
    }

    static string GetDisplayName(GameObject go)
    {
        StationNode node = StationNode.EnsureOn(go);
        return node != null ? node.DisplayName : go.name;
    }

    static Vector3 GetAnchor(GameObject go)
    {
        Bounds b = GetBounds(go);
        return new Vector3(b.center.x, b.max.y + 0.1f, b.center.z);
    }

    static Bounds GetBounds(GameObject go)
    {
        var renderers = go.GetComponentsInChildren<Renderer>();
        bool found = false;
        Bounds bounds = new Bounds(go.transform.position, Vector3.one);
        foreach (Renderer renderer in renderers)
        {
            if (renderer == null || renderer is LineRenderer || renderer.GetComponentInParent<Canvas>() != null)
                continue;
            if (!found) { bounds = renderer.bounds; found = true; }
            else bounds.Encapsulate(renderer.bounds);
        }
        if (found) return bounds;
        Collider col = go.GetComponentInChildren<Collider>();
        return col != null ? col.bounds : bounds;
    }

    Material GetLineMaterial()
    {
        if (lineMaterial == null)
            lineMaterial = CreateMaterial(Color.white);
        return lineMaterial;
    }

    void CreateSelectedItemPreview(GameObject station)
    {
        if (station == null) return;

        var indicators = new List<(ItemDefinition item, bool input)>();
        if (station.GetComponent<HeatLampStation>() != null)
            AddPickupIncomingItems(station, indicators);
        else
        {
            AddMissingStationInputs(station, indicators);

            ItemDefinition output = GetSelectedStationItem(station);
            if (output != null)
                indicators.Add((output, false));
        }

        if (indicators.Count == 0) return;
        float verticalSpacing = 0.72f;
        for (int i = 0; i < indicators.Count; i++)
        {
            if (IsPreviewHiddenByCompletedFlow(station, indicators[i].item, indicators[i].input))
                continue;
            // Inputs are added first and the output last. Place the output at
            // the bottom of the stack, closest to the station, with inputs
            // stacked upward above it.
            float verticalOffset = (indicators.Count - 1 - i) * verticalSpacing;
            Color ringColor = indicators[i].input
                ? new Color(0.22f, 0.56f, 1f, 1f)
                : new Color(1f, 0.55f, 0.16f, 1f);
            bool connected = IsPreviewItemConnected(station, indicators[i].item, indicators[i].input);
            CreateSelectedItemPreview(station, indicators[i].item, verticalOffset, ringColor, connected,
                indicators[i].input);
        }
    }

    static void AddPickupIncomingItems(GameObject pickup,
        List<(ItemDefinition item, bool input)> indicators)
    {
        ProductionManager production = ProductionManager.Instance;
        if (pickup == null || indicators == null || production?.productionFlows == null) return;

        foreach (ProductionFlowPlan flow in production.productionFlows)
        {
            if (flow == null) continue;
            flow.EnsureLegacyConnections();
            if (flow.connections == null) continue;
            foreach (ProductionFlowConnection edge in flow.connections)
            {
                if (edge == null || edge.to != pickup || edge.from == null) continue;
                ItemDefinition item = GetSelectedStationItem(edge.from);
                if (item == null) continue;
                bool alreadyAdded = false;
                foreach (var existing in indicators)
                    if (existing.item == item)
                    {
                        alreadyAdded = true;
                        break;
                    }
                if (!alreadyAdded) indicators.Add((item, true));
            }
        }
    }

    void DrawAllStationPreviews()
    {
        StationNode[] stations = FindObjectsByType<StationNode>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int i = 0; i < stations.Length; i++)
        {
            StationNode station = stations[i];
            if (station == null || !station.gameObject.scene.IsValid()) continue;
            CreateSelectedItemPreview(station.gameObject);
        }
    }

    void CreateSelectedItemPreview(GameObject station, ItemDefinition item, float verticalOffset,
        Color ringColor, bool connected, bool isInput)
    {
        if (item == null || item.prefab == null || visualsRoot == null) return;

        Texture thumbnail = ItemPreviewThumbnails.Get(item);
        if (thumbnail == null) return;

        var badge = new GameObject("FlowRecipePreview_" + station.name + "_" + item.name,
            typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
        FlowStationRecipePreviewBadge previewBadge = badge.AddComponent<FlowStationRecipePreviewBadge>();
        previewBadge.station = StationNode.EnsureOn(station);
        previewBadge.item = item;
        previewBadge.isInput = isInput;
        badge.transform.SetParent(visualsRoot, false);
        badge.GetComponent<CanvasGroup>().alpha = connected
            && IsPreviewInIncompleteFlow(station, item, isInput) ? 0.25f : 1f;
        Canvas canvas = badge.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = Camera.main;
        canvas.overrideSorting = true;
        canvas.sortingOrder = 30;
        badge.AddComponent<UnityEngine.UI.GraphicRaycaster>();
        RectTransform badgeRect = badge.GetComponent<RectTransform>();
        badgeRect.sizeDelta = new Vector2(96f, 96f);
        badgeRect.localScale = Vector3.one * 0.006f;

        var borderObject = new GameObject("CircularBorder", typeof(RectTransform),
            typeof(UnityEngine.UI.Image));
        borderObject.transform.SetParent(badge.transform, false);
        RectTransform borderRect = borderObject.GetComponent<RectTransform>();
        borderRect.anchorMin = borderRect.anchorMax = new Vector2(0.5f, 0.5f);
        borderRect.sizeDelta = new Vector2(96f, 96f);
        UnityEngine.UI.Image border = borderObject.GetComponent<UnityEngine.UI.Image>();
        border.sprite = GetCircleSprite();
        border.color = ringColor;
        border.raycastTarget = true;

        UnityEngine.UI.Button previewButton = borderObject.AddComponent<UnityEngine.UI.Button>();
        previewButton.targetGraphic = border;
        previewButton.transition = UnityEngine.UI.Selectable.Transition.ColorTint;
        UnityEngine.UI.ColorBlock buttonColors = previewButton.colors;
        buttonColors.normalColor = Color.white;
        buttonColors.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
        buttonColors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
        buttonColors.selectedColor = Color.white;
        previewButton.colors = buttonColors;
        previewButton.navigation = new UnityEngine.UI.Navigation
        {
            mode = UnityEngine.UI.Navigation.Mode.None
        };
        ItemDefinition clickedItem = item;
        bool clickedInput = isInput;
        StationNode clickedStation = StationNode.EnsureOn(station);
        previewButton.onClick.AddListener(() =>
        {
            InventoryUI inventoryUi = FindFirstObjectByType<InventoryUI>();
            if (inventoryUi != null)
                inventoryUi.PlaceRecommendedStationForPreview(clickedStation, clickedItem, clickedInput);
        });

        var maskObject = new GameObject("CircularPreview", typeof(RectTransform),
            typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Mask));
        maskObject.transform.SetParent(borderObject.transform, false);
        RectTransform maskRect = maskObject.GetComponent<RectTransform>();
        maskRect.anchorMin = maskRect.anchorMax = new Vector2(0.5f, 0.5f);
        maskRect.sizeDelta = new Vector2(84f, 84f);
        UnityEngine.UI.Image maskImage = maskObject.GetComponent<UnityEngine.UI.Image>();
        maskImage.sprite = GetCircleSprite();
        maskImage.color = ItemPreviewThumbnails.BackgroundColor;
        maskImage.raycastTarget = true;
        maskObject.GetComponent<UnityEngine.UI.Mask>().showMaskGraphic = true;

        var imageObject = new GameObject("RecipeThumbnail", typeof(RectTransform),
            typeof(UnityEngine.UI.RawImage));
        imageObject.transform.SetParent(maskObject.transform, false);
        RectTransform imageRect = imageObject.GetComponent<RectTransform>();
        imageRect.anchorMin = Vector2.zero;
        imageRect.anchorMax = Vector2.one;
        imageRect.offsetMin = Vector2.zero;
        imageRect.offsetMax = Vector2.zero;
        UnityEngine.UI.RawImage image = imageObject.GetComponent<UnityEngine.UI.RawImage>();
        image.texture = thumbnail;
        image.color = Color.white;
        image.raycastTarget = false;

        GetPreviewRateValues(station, item, isInput,
            out float requiredRate, out float predictedRate);
        var rateObject = new GameObject("RateValue", typeof(RectTransform),
            typeof(UnityEngine.UI.Image));
        rateObject.transform.SetParent(badge.transform, false);
        RectTransform rateRect = (RectTransform)rateObject.transform;
        rateRect.anchorMin = rateRect.anchorMax = new Vector2(1f, 0.5f);
        rateRect.pivot = new Vector2(0f, 0.5f);
        rateRect.anchoredPosition = new Vector2(2f, 0f);
        rateRect.sizeDelta = new Vector2(58f, 50f);
        UnityEngine.UI.Image rateBackground = rateObject.GetComponent<UnityEngine.UI.Image>();
        rateBackground.color = new Color(0.055f, 0.075f, 0.1f, 0.96f);
        rateBackground.raycastTarget = false;

        CreatePreviewRateNumber(rateObject.transform, "RequiredRate",
            requiredRate.ToString("0.#"), new Color(0.38f, 0.78f, 1f, 1f), 0.68f);
        CreatePreviewRateNumber(rateObject.transform, "PredictedRate",
            predictedRate.ToString("0.#"), new Color(1f, 0.73f, 0.3f, 1f), 0.32f);

        if (connected)
        {
            var checkObject = new GameObject("ConnectedCheck", typeof(RectTransform),
                typeof(UnityEngine.UI.Image));
            checkObject.transform.SetParent(badge.transform, false);
            RectTransform checkRect = (RectTransform)checkObject.transform;
            checkRect.anchorMin = checkRect.anchorMax = new Vector2(1f, 1f);
            checkRect.pivot = new Vector2(1f, 1f);
            checkRect.anchoredPosition = new Vector2(-2f, -2f);
            checkRect.sizeDelta = new Vector2(40f, 40f);
            UnityEngine.UI.Image check = checkObject.GetComponent<UnityEngine.UI.Image>();
            check.sprite = GameIconLibrary.GetSprite(GameIconId.Checkmark);
            check.preserveAspect = true;
            check.color = new Color(0.35f, 1f, 0.65f, 1f);
            check.raycastTarget = false;
        }

        Bounds stationBounds = GetBounds(station);
        // Keep the preview stack centered over the station. Only the badge
        // facing direction billboards toward the player.
        badgeRect.position = new Vector3(stationBounds.center.x,
            stationBounds.max.y + 0.75f + verticalOffset, stationBounds.center.z);
        recipePreviewBadges.Add(badge.transform);
    }

    static void CreatePreviewRateNumber(Transform parent, string objectName, string value,
        Color color, float verticalAnchor)
    {
        var rateTextObject = new GameObject(objectName, typeof(RectTransform),
            typeof(TextMeshProUGUI));
        rateTextObject.transform.SetParent(parent, false);
        RectTransform rateTextRect = (RectTransform)rateTextObject.transform;
        rateTextRect.anchorMin = new Vector2(0f, verticalAnchor);
        rateTextRect.anchorMax = new Vector2(1f, verticalAnchor);
        rateTextRect.pivot = new Vector2(0.5f, 0.5f);
        rateTextRect.sizeDelta = new Vector2(-4f, 22f);
        TextMeshProUGUI rateText = rateTextObject.GetComponent<TextMeshProUGUI>();
        if (TMP_Settings.defaultFontAsset != null) rateText.font = TMP_Settings.defaultFontAsset;
        rateText.text = value;
        rateText.fontSize = 18f;
        rateText.fontStyle = FontStyles.Bold;
        rateText.color = color;
        rateText.alignment = TextAlignmentOptions.Center;
        rateText.textWrappingMode = TextWrappingModes.NoWrap;
        rateText.enableAutoSizing = true;
        rateText.fontSizeMin = 11f;
        rateText.fontSizeMax = 18f;
        rateText.raycastTarget = false;
    }

    static void GetPreviewRateValues(GameObject station, ItemDefinition item, bool isInput,
        out float requiredRate, out float predictedRate)
    {
        requiredRate = 0f;
        predictedRate = 0f;
        if (station == null || item == null) return;

        if (isInput)
        {
            if (station.GetComponent<HeatLampStation>() != null)
            {
                ProductionManager pickupProduction = ProductionManager.Instance;
                requiredRate = pickupProduction != null && pickupProduction.orderConfig != null
                    ? pickupProduction.orderConfig.GetCustomerDemandPerMinute(item) : 0f;
                predictedRate = pickupProduction != null
                    ? pickupProduction.GetPredictedOutputPerMinute(item) : 0f;
                predictedRate = Mathf.Min(requiredRate, Mathf.Max(0f, predictedRate));
                return;
            }

            requiredRate = GetPreviewInputRequirementRate(station, item);
            ProductionManager production = ProductionManager.Instance;
            if (production?.productionFlows == null) return;
            foreach (ProductionFlowPlan flow in production.productionFlows)
            {
                if (flow == null) continue;
                flow.EnsureLegacyConnections();
                if (flow.connections == null) continue;
                foreach (ProductionFlowConnection edge in flow.connections)
                {
                    if (edge?.from == null || edge.to != station
                        || GetSelectedStationItem(edge.from) != item)
                        continue;
                    predictedRate += GetPredictedStationOutputRate(edge.from, flow);
                }
            }
            requiredRate = Mathf.Max(0f, requiredRate);
            predictedRate = Mathf.Min(requiredRate, Mathf.Max(0f, predictedRate));
            return;
        }

        ProductionManager manager = ProductionManager.Instance;
        if (manager == null) return;
        requiredRate = GetRequiredOutputRate(station, item, manager);

        StationNode outputNode = station.GetComponent<StationNode>();
        if (outputNode == null) outputNode = StationNode.EnsureOn(station);
        if (outputNode != null)
        {
            outputNode.EnsureIoDefaults();
            float configuredOutput = Mathf.Max(0f, outputNode.outputAmountPerMinute);
            if (manager.productionFlows == null) return;
            foreach (ProductionFlowPlan flow in manager.productionFlows)
            {
                if (flow == null || flow.stations == null || !flow.stations.Contains(station)) continue;
                flow.EnsureLegacyConnections();
                predictedRate = Mathf.Max(predictedRate,
                    GetPredictedStationOutputRate(station, flow, configuredOutput));
            }
        }

        requiredRate = Mathf.Max(0f, requiredRate);
        predictedRate = Mathf.Min(requiredRate, Mathf.Max(0f, predictedRate));
    }

    static float GetRequiredOutputRate(GameObject source, ItemDefinition item,
        ProductionManager manager)
    {
        if (source == null || item == null || manager == null) return 0f;
        float menuDemand = manager.orderConfig != null
            ? manager.orderConfig.GetCustomerDemandPerMinute(item) : 0f;
        if (menuDemand > 0.01f) return menuDemand;

        float connectedNeed = 0f;
        var countedConsumers = new HashSet<GameObject>();
        if (manager.productionFlows != null)
        {
            foreach (ProductionFlowPlan flow in manager.productionFlows)
            {
                if (flow == null) continue;
                flow.EnsureLegacyConnections();
                if (flow.connections == null) continue;

                var visited = new HashSet<GameObject> { source };
                var pending = new Queue<GameObject>();
                pending.Enqueue(source);
                while (pending.Count > 0)
                {
                    GameObject current = pending.Dequeue();
                    foreach (ProductionFlowConnection edge in flow.connections)
                    {
                        if (edge == null || edge.from != current || edge.to == null
                            || edge.to.GetComponent<HeatLampStation>() != null)
                            continue;
                        if (countedConsumers.Add(edge.to))
                            connectedNeed += GetPreviewInputRequirementRate(edge.to, item);
                        if (visited.Add(edge.to)) pending.Enqueue(edge.to);
                    }
                }
            }
        }

        if (connectedNeed > 0.01f) return connectedNeed;

        // Still show recipe need when the source has not been linked yet. This
        // makes the demand visible while players are planning the flow itself.
        float configuredNeed = 0f;
        StationNode[] stations = FindObjectsByType<StationNode>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (StationNode station in stations)
        {
            if (station == null || station.gameObject == source) continue;
            configuredNeed += GetPreviewInputRequirementRate(station.gameObject, item);
        }
        return configuredNeed;
    }

    static float GetPreviewInputRequirementRate(GameObject station, ItemDefinition item)
    {
        if (station == null || item == null) return 0f;
        StationNode node = station.GetComponent<StationNode>();
        if (node == null) node = StationNode.EnsureOn(station);
        if (node == null) return 0f;
        node.EnsureIoDefaults();
        float outputRate = Mathf.Max(0f, node.outputAmountPerMinute);

        AssemblyStation assembly = station.GetComponent<AssemblyStation>();
        if (assembly != null)
        {
            AssemblyRecipeDefinition recipe = assembly.GetSelectedRecipe();
            if (recipe == null) return 0f;
            int amount = 0;
            if (recipe.RequiresProcessedInput && recipe.processedInput == item)
                amount += Mathf.Max(1, recipe.processedInputAmount);
            if (recipe.pantryInput == item)
                amount += Mathf.Max(1, recipe.pantryInputAmount);
            if (assembly.IsMk2 && recipe.thirdInput == item)
                amount += Mathf.Max(1, recipe.thirdInputAmount);
            return outputRate * amount;
        }

        GrillStation grill = station.GetComponent<GrillStation>();
        if (grill != null)
        {
            bool primary = grill.GetSelectedInput() == item;
            bool secondary = grill.GetSelectedSecondaryInput() == item;
            return outputRate * ((primary ? 1 : 0) + (secondary ? 1 : 0));
        }

        FryerStation fryer = station.GetComponent<FryerStation>();
        if (fryer != null) return fryer.GetSelectedInput() == item ? outputRate : 0f;

        CuttingStation cutting = station.GetComponent<CuttingStation>();
        if (cutting != null)
            return cutting.GetSelectedRecipe()?.input == item ? outputRate : 0f;

        return 0f;
    }

    static float GetPredictedStationOutputRate(GameObject station, ProductionFlowPlan flow,
        float configuredOutput = -1f)
    {
        if (station == null || flow == null) return 0f;
        StationNode node = station.GetComponent<StationNode>();
        if (node == null) node = StationNode.EnsureOn(station);
        if (node == null) return 0f;
        node.EnsureIoDefaults();
        if (configuredOutput < 0f) configuredOutput = node.outputAmountPerMinute;
        WorkflowAnalysis.FlowLayoutMetrics metrics = WorkflowAnalysis.AnalyzeFlowLayout(flow);
        if (metrics.stationCapacityPerMinute <= 0.01f) return 0f;
        float predictedShare = Mathf.Clamp01(
            metrics.effectiveOutputPerMinute / metrics.stationCapacityPerMinute);
        return Mathf.Max(0f, configuredOutput) * predictedShare;
    }

    static void AddMissingStationInputs(GameObject station,
        List<(ItemDefinition item, bool input)> indicators)
    {
        if (station == null || indicators == null) return;

        AssemblyStation assembly = station.GetComponent<AssemblyStation>();
        if (assembly != null)
        {
            AssemblyRecipeDefinition recipe = assembly.GetSelectedRecipe();
            if (recipe == null) return;
            if (recipe.RequiresProcessedInput)
                AddMissingInput(indicators, recipe.processedInput,
                    Mathf.Max(1, recipe.processedInputAmount), assembly.GetHeldInputCount(recipe.processedInput));
            AddMissingInput(indicators, recipe.pantryInput,
                Mathf.Max(1, recipe.pantryInputAmount), assembly.GetHeldInputCount(recipe.pantryInput));
            AddMissingInput(indicators, recipe.thirdInput,
                Mathf.Max(1, recipe.thirdInputAmount), assembly.GetHeldInputCount(recipe.thirdInput));
            return;
        }

        GrillStation grill = station.GetComponent<GrillStation>();
        if (grill != null)
        {
            AddMissingInput(indicators, grill.GetSelectedInput(), 1,
                grill.GetHeldInputCount(grill.GetSelectedInput()));
            ItemDefinition secondary = grill.GetSelectedSecondaryInput();
            AddMissingInput(indicators, secondary, 1, grill.GetHeldInputCount(secondary));
            return;
        }

        CuttingStation cutting = station.GetComponent<CuttingStation>();
        if (cutting != null)
        {
            CuttingRecipeDefinition recipe = cutting.GetSelectedRecipe();
            if (recipe != null)
                AddMissingInput(indicators, recipe.input, 1, cutting.GetHeldInputCount(recipe.input));
            return;
        }

        FryerStation fryer = station.GetComponent<FryerStation>();
        if (fryer != null)
            AddMissingInput(indicators, fryer.GetSelectedInput(), 1,
                fryer.GetHeldInputCount(fryer.GetSelectedInput()));
    }

    static void AddMissingInput(List<(ItemDefinition item, bool input)> indicators,
        ItemDefinition item, int required, int held)
    {
        if (item == null || held >= required) return;
        for (int i = 0; i < indicators.Count; i++)
            if (indicators[i].input && indicators[i].item == item) return;
        indicators.Add((item, true));
    }

    static bool IsPreviewItemConnected(GameObject station, ItemDefinition item, bool input)
    {
        ProductionManager production = ProductionManager.Instance;
        if (station == null || item == null || production?.productionFlows == null) return false;

        foreach (ProductionFlowPlan flow in production.productionFlows)
        {
            if (flow == null) continue;
            flow.EnsureLegacyConnections();
            if (flow.connections == null) continue;
            foreach (ProductionFlowConnection edge in flow.connections)
            {
                if (edge?.from == null || edge.to == null) continue;
                if (input && edge.to == station && GetSelectedStationItem(edge.from) == item
                    && StationRequiresInput(station, item))
                    return true;
                if (!input && edge.from == station
                    && (edge.to.GetComponent<HeatLampStation>() != null
                        || StationRequiresInput(edge.to, item)))
                    return true;
            }
        }
        return false;
    }

    static bool StationRequiresInput(GameObject station, ItemDefinition item)
    {
        if (station == null || item == null) return false;
        if (station.GetComponent<HeatLampStation>() != null) return true;
        AssemblyStation assembly = station.GetComponent<AssemblyStation>();
        if (assembly != null)
        {
            AssemblyRecipeDefinition recipe = assembly.GetSelectedRecipe();
            return recipe != null && ((recipe.RequiresProcessedInput && recipe.processedInput == item)
                || recipe.pantryInput == item || recipe.thirdInput == item);
        }
        GrillStation grill = station.GetComponent<GrillStation>();
        if (grill != null)
            return grill.GetSelectedInput() == item || grill.GetSelectedSecondaryInput() == item;
        CuttingStation cutting = station.GetComponent<CuttingStation>();
        if (cutting != null) return cutting.GetSelectedRecipe()?.input == item;
        FryerStation fryer = station.GetComponent<FryerStation>();
        return fryer != null && fryer.GetSelectedInput() == item;
    }

    void FaceRecipePreviewsTowardCamera()
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        for (int i = recipePreviewBadges.Count - 1; i >= 0; i--)
        {
            Transform badge = recipePreviewBadges[i];
            if (badge == null)
            {
                recipePreviewBadges.RemoveAt(i);
                continue;
            }
            badge.rotation = Quaternion.LookRotation(badge.position - cam.transform.position,
                cam.transform.up);
        }
    }

    Sprite GetCircleSprite()
    {
        if (circleSprite != null) return circleSprite;
        const int size = 64;
        circleTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "FlowRecipeCircle",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[size * size];
        float center = (size - 1) * 0.5f;
        float radius = center - 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float distance = Vector2.Distance(new Vector2(x, y), new Vector2(center, center));
                byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(radius + 1f - distance) * 255f);
                pixels[y * size + x] = new Color32(255, 255, 255, alpha);
            }
        circleTexture.SetPixels32(pixels);
        circleTexture.Apply(false, true);
        circleSprite = Sprite.Create(circleTexture, new Rect(0f, 0f, size, size),
            new Vector2(0.5f, 0.5f), 100f);
        circleSprite.name = "FlowRecipeCircleSprite";
        return circleSprite;
    }

    static ItemDefinition GetSelectedStationItem(GameObject station)
    {
        if (station == null) return null;

        PantryStation pantry = station.GetComponent<PantryStation>();
        if (pantry != null) return pantry.selectedItem;

        FreezerStation freezer = station.GetComponent<FreezerStation>();
        if (freezer != null) return freezer.selectedItem;

        GrillStation grill = station.GetComponent<GrillStation>();
        if (grill != null) return grill.GetSelectedOutput();

        CuttingStation cutting = station.GetComponent<CuttingStation>();
        if (cutting != null)
        {
            CuttingRecipeDefinition recipe = cutting.GetSelectedRecipe();
            return recipe != null ? recipe.output : cutting.selectedProduct;
        }

        AssemblyStation assembly = station.GetComponent<AssemblyStation>();
        if (assembly != null)
        {
            AssemblyRecipeDefinition recipe = assembly.GetSelectedRecipe();
            return recipe != null ? recipe.output : assembly.selectedProduct;
        }

        ProductionManager production = ProductionManager.Instance;
        if (station.GetComponent<FryerStation>() != null)
            return production != null ? production.CookedPotatoItem : null;
        if (station.GetComponent<DrinkStation>() != null)
            return production != null && production.orderConfig != null
                ? production.orderConfig.drinkItem : null;
        return null;
    }

    Material GetMarkerCenterMaterial()
    {
        if (markerCenterMaterial == null)
            markerCenterMaterial = CreateMaterial(new Color(0.055f, 0.075f, 0.1f, 0.92f));
        return markerCenterMaterial;
    }

    Material GetArrowMaterial()
    {
        if (arrowMaterial == null)
            arrowMaterial = CreateMaterial(Color.white);
        return arrowMaterial;
    }

    static Material CreateMaterial(Color color)
    {
        Shader shader = Shader.Find("Sprites/Default")
                        ?? Shader.Find("Universal Render Pipeline/Unlit")
                        ?? Shader.Find("Unlit/Color");
        var material = new Material(shader);
        material.color = color;
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        return material;
    }

    static bool Approximately(Color a, Color b)
    {
        return Mathf.Abs(a.r - b.r) < 0.001f
            && Mathf.Abs(a.g - b.g) < 0.001f
            && Mathf.Abs(a.b - b.b) < 0.001f;
    }

    void EnsureRoot()
    {
        if (visualsRoot != null) return;
        var go = new GameObject("WorkerFlowVisuals");
        go.transform.SetParent(transform, false);
        visualsRoot = go.transform;
        linesRoot = new GameObject("Routes").transform;
        linesRoot.SetParent(visualsRoot, false);
    }

    LineRenderer GetRouteLine(string routeName)
    {
        // A move can redraw the overlay on every new tile. Reuse the renderers
        // so that updating a route does not create and destroy their objects.
        if (activeLineCount == lines.Count)
        {
            var go = new GameObject(routeName);
            go.transform.SetParent(linesRoot, false);
            lines.Add(go.AddComponent<LineRenderer>());
        }
        LineRenderer line = lines[activeLineCount++];
        line.gameObject.name = routeName;
        line.enabled = true;
        return line;
    }

    void ClearVisuals()
    {
        for (int i = 0; i < activeLineCount; i++) lines[i].enabled = false;
        activeLineCount = 0;
        flowConnectionHitTargets.Clear();
        backgroundSegments.Clear();
        recipePreviewBadges.Clear();
        tutorialStartLabel = null;
        for (int i = 0; i < generatedMeshes.Count; i++)
            if (generatedMeshes[i] != null) Destroy(generatedMeshes[i]);
        generatedMeshes.Clear();
        if (visualsRoot == null) return;
        for (int i = visualsRoot.childCount - 1; i >= 0; i--)
        {
            Transform child = visualsRoot.GetChild(i);
            if (child == linesRoot) continue;
            child.gameObject.SetActive(false);
            Destroy(child.gameObject);
        }
    }

    void RegisterFlowConnectionHitTarget(ProductionFlowPlan flow,
        ProductionFlowConnection connection, List<Vector3> points)
    {
        if (flow == null || connection == null || points == null || points.Count < 2) return;
        flowConnectionHitTargets.Add(new FlowConnectionHitTarget
        {
            flow = flow,
            from = connection.from,
            to = connection.to,
            points = points.ToArray()
        });
    }

    public bool TryGetFlowConnectionAtScreenPoint(Vector2 screenPoint, float maxDistancePixels,
        out ProductionFlowPlan flow, out GameObject from, out GameObject to)
    {
        flow = null;
        from = null;
        to = null;
        Camera cam = Camera.main;
        if (cam == null) return false;
        float closest = maxDistancePixels;
        for (int i = 0; i < flowConnectionHitTargets.Count; i++)
        {
            FlowConnectionHitTarget target = flowConnectionHitTargets[i];
            if (target == null || target.flow == null || target.from == null || target.to == null
                || target.points == null || target.points.Length < 2) continue;
            for (int pointIndex = 1; pointIndex < target.points.Length; pointIndex++)
            {
                Vector3 a = cam.WorldToScreenPoint(target.points[pointIndex - 1]);
                Vector3 b = cam.WorldToScreenPoint(target.points[pointIndex]);
                if (a.z <= 0f || b.z <= 0f) continue;
                float distance = DistanceToSegment(screenPoint, a, b);
                if (distance >= closest) continue;
                closest = distance;
                flow = target.flow;
                from = target.from;
                to = target.to;
            }
        }
        return flow != null;
    }

    static float DistanceToSegment(Vector2 point, Vector3 a, Vector3 b)
    {
        Vector2 start = new Vector2(a.x, a.y);
        Vector2 delta = new Vector2(b.x - a.x, b.y - a.y);
        float lengthSquared = delta.sqrMagnitude;
        if (lengthSquared < 0.001f) return Vector2.Distance(point, start);
        float t = Mathf.Clamp01(Vector2.Dot(point - start, delta) / lengthSquared);
        return Vector2.Distance(point, start + delta * t);
    }

    static void DestroyMaterial(Material material)
    {
        if (material != null)
            Destroy(material);
    }
}
