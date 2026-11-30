using System.Collections.Generic;
using UnityEngine;

public class GridManager : MonoBehaviour
{
    public static GridManager Instance { get; private set; }

    public Transform floor;
    public float cellSize = 1f;
    public bool drawGizmos = true;

    [Header("Expansion")]
    [Tooltip("Native size of a Unity Plane mesh (default Plane is 10x10). Used when scaling the floor.")]
    public float floorMeshWorldSize = 10f;
    [Tooltip("Customer floor that extends south with the work floor. Auto-finds CustomerFloor when empty.")]
    public Transform customerFloor;
    [Tooltip("Divider counter that extends south with the floors. Auto-finds Countertop when empty.")]
    public Transform dividerCounter;
    [Tooltip("Maximum grid width (cells) the player can expand to.")]
    public int maxWidth = 30;
    [Tooltip("Maximum grid height / depth (cells) the player can expand to.")]
    public int maxHeight = 30;

    [Header("Floor texture")]
    [Tooltip("When on, material tiling is set to Width/Height so the pattern stays grid-sized and does not grow when the floor expands. Requires a Repeat-wrapped texture (e.g. URP Lit), not a fixed-frequency Shader Graph checker.")]
    public bool syncFloorTextureToGrid = true;
    [Tooltip("How many texture repeats per grid cell (1 = one tile per cell).")]
    public float textureTilesPerCell = 1f;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public Node[,] Nodes { get; private set; }
    public Vector3 Origin { get; private set; }

    public bool HasBaseline { get; private set; }
    public Vector3 BaselineOrigin { get; private set; }
    public int BaselineWidth { get; private set; }
    public int BaselineHeight { get; private set; }

    // Path searches run often for workers and customers. Reuse the search
    // containers instead of allocating several collections for every request.
    readonly List<(int x, int y, float g, float f)> pathOpen = new List<(int x, int y, float g, float f)>();
    readonly HashSet<(int x, int y)> pathClosed = new HashSet<(int x, int y)>();
    readonly Dictionary<(int x, int y), (int x, int y)> pathParent = new Dictionary<(int x, int y), (int x, int y)>();
    readonly Dictionary<(int x, int y), float> pathBestG = new Dictionary<(int x, int y), float>();
    readonly List<(int x, int y)> pathCells = new List<(int x, int y)>();
    readonly Dictionary<StationInteractionTiles, List<Vector2Int>> interactionBuildReservations =
        new Dictionary<StationInteractionTiles, List<Vector2Int>>();
    readonly List<Vector3> interactionPositionScratch = new List<Vector3>();

    /// <summary>Fired after Width/Height/Origin/Nodes change (e.g. expand).</summary>
    public event System.Action GridChanged;

    void Awake()
    {
        Instance = this;
        if (GetComponent<KitchenPerimeterWalls>() == null)
            gameObject.AddComponent<KitchenPerimeterWalls>();
        RebuildFromFloor();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    [ContextMenu("Rebuild Grid From Floor")]
    public void RebuildFromFloorMenu() => RebuildFromFloor();

    public void SetGridVisible(bool visible)
    {
        drawGizmos = visible;
    }

    public void RebuildFromFloor()
    {
        if (!floor) { Debug.LogError("Assign floor Transform."); return; }

        var r = floor.GetComponentInChildren<Renderer>();
        Bounds b;
        if (r != null) b = r.bounds;
        else
        {
            Vector3 size = new Vector3(floor.localScale.x * floorMeshWorldSize, 0f, floor.localScale.z * floorMeshWorldSize);
            b = new Bounds(floor.position, size);
        }

        Width = Mathf.Max(1, Mathf.FloorToInt(b.size.x / cellSize));
        Height = Mathf.Max(1, Mathf.FloorToInt(b.size.z / cellSize));

        Origin = new Vector3(b.min.x, floor.position.y, b.min.z);

        Nodes = new Node[Width, Height];
        for (int x = 0; x < Width; x++)
            for (int y = 0; y < Height; y++)
            {
                Vector3 world = CellToWorld(x, y);
                Nodes[x, y] = new Node(x, y, world);
            }

        ResyncOccupancyFromScene();
        SyncFloorTextureTiling();
        RememberBaseline();
        RefreshExpandWalls();
    }

    void RememberBaseline()
    {
        if (HasBaseline || Width <= 0 || Height <= 0) return;
        BaselineOrigin = Origin;
        BaselineWidth = Width;
        BaselineHeight = Height;
        HasBaseline = true;
    }

    void RefreshExpandWalls()
    {
        var walls = GetComponent<KitchenPerimeterWalls>();
        if (walls == null)
            walls = gameObject.AddComponent<KitchenPerimeterWalls>();

        walls.generateAtRuntime = true;
        walls.buildWorkNorth = true;
        walls.buildWorkWest = true;
        walls.buildWorkSouth = true;
        walls.buildWorkEastProtrusions = true;
        walls.buildCustomerEast = true;
        walls.buildCustomerSouth = true;
        if (walls.customerFloor == null)
        {
            var cf = GameObject.Find("CustomerFloor");
            if (cf != null) walls.customerFloor = cf.transform;
        }
        if (walls.customerFloor != null)
        {
            var extension = walls.customerFloor.GetComponent<CustomerFloorRuntimeExtension>();
            if (extension == null) extension = walls.customerFloor.gameObject.AddComponent<CustomerFloorRuntimeExtension>();
            extension.ApplyOneTileNorthEast(cellSize);
        }
        walls.FitToGrid();
        ResyncOccupancyFromScene();
    }

    /// <summary>
    /// Grow the placeable grid by the given cell counts along -X and -Z
    /// (opposite of the floor's +X/+Z extent). Existing placements stay put;
    /// Origin and occupancy indices shift to match.
    /// </summary>
    public bool TryExpand(int addWidth, int addHeight)
    {
        addWidth = Mathf.Max(0, addWidth);
        addHeight = Mathf.Max(0, addHeight);
        if (addWidth == 0 && addHeight == 0) return false;
        if (Nodes == null || Width <= 0 || Height <= 0)
            RebuildFromFloor();
        if (Nodes == null) return false;

        int newW = Width + addWidth;
        int newH = Height + addHeight;
        if (newW > maxWidth || newH > maxHeight)
            return false;

        // Grow toward -X / -Z: Origin moves, old cells shift up in index space
        Vector3 newOrigin = Origin + new Vector3(-addWidth * cellSize, 0f, -addHeight * cellSize);
        ResizeFloorToCells(newW, newH, newOrigin);

        Width = newW;
        Height = newH;
        Origin = newOrigin;
        ResizeCustomerFloorToDepth(newH, newOrigin);
        ResizeDividerCounterToDepth(newH, newOrigin, addHeight);
        SyncFloorTextureTiling();

        Nodes = new Node[Width, Height];
        for (int x = 0; x < Width; x++)
            for (int y = 0; y < Height; y++)
                Nodes[x, y] = new Node(x, y, CellToWorld(x, y));

        ResyncOccupancyFromScene();
        RefreshExpandWalls();
        return true;
    }

    /// <summary>True if expanding by these amounts would stay under max size.</summary>
    public bool CanExpand(int addWidth, int addHeight)
    {
        addWidth = Mathf.Max(0, addWidth);
        addHeight = Mathf.Max(0, addHeight);
        if (addWidth == 0 && addHeight == 0) return false;
        return Width + addWidth <= maxWidth && Height + addHeight <= maxHeight;
    }

    /// <summary>
    /// Reverse of TryExpand: remove the strip that was added along -X / -Z.
    /// Fails if that strip is occupied or the grid would shrink below 1x1.
    /// </summary>
    public bool TryShrink(int removeWidth, int removeHeight)
    {
        if (!CanShrink(removeWidth, removeHeight))
            return false;

        int newW = Width - removeWidth;
        int newH = Height - removeHeight;
        Vector3 newOrigin = Origin + new Vector3(removeWidth * cellSize, 0f, removeHeight * cellSize);
        ResizeFloorToCells(newW, newH, newOrigin);

        Width = newW;
        Height = newH;
        Origin = newOrigin;
        ResizeCustomerFloorToDepth(newH, newOrigin);
        ResizeDividerCounterToDepth(newH, newOrigin, -removeHeight);
        SyncFloorTextureTiling();

        Nodes = new Node[Width, Height];
        for (int x = 0; x < Width; x++)
            for (int y = 0; y < Height; y++)
                Nodes[x, y] = new Node(x, y, CellToWorld(x, y));

        ResyncOccupancyFromScene();
        RefreshExpandWalls();
        return true;
    }

    /// <summary>
    /// True if the newest expansion strip has no stations and shrinking would not go
    /// below the original kitchen. Perimeter expand-walls do not block undo.
    /// </summary>
    public bool CanShrink(int removeWidth, int removeHeight)
    {
        removeWidth = Mathf.Max(0, removeWidth);
        removeHeight = Mathf.Max(0, removeHeight);
        if (removeWidth == 0 && removeHeight == 0) return false;
        if (Nodes == null || Width <= 0 || Height <= 0) return false;
        if (Width - removeWidth < 1 || Height - removeHeight < 1) return false;
        if (HasBaseline && (Width - removeWidth < BaselineWidth || Height - removeHeight < BaselineHeight))
            return false;
        return !StripHasPlacedStation(removeWidth, removeHeight);
    }

    bool StripHasPlacedStation(int removeWidth, int removeHeight)
    {
        var footprints = FindObjectsByType<BuildFootprint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (var fp in footprints)
        {
            if (fp == null || ShouldIgnoreOccupancyObject(fp.gameObject)) continue;
            if (fp.GetComponentInParent<KitchenPerimeterWalls>() != null) continue;
            if (FootprintTouchesStrip(fp.gameObject, fp, removeWidth, removeHeight))
                return true;
        }

        var stations = FindObjectsByType<StationNode>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (var station in stations)
        {
            if (station == null || ShouldIgnoreOccupancyObject(station.gameObject)) continue;
            if (station.GetComponent<BuildFootprint>() != null) continue;
            if (FootprintTouchesStrip(station.gameObject, null, removeWidth, removeHeight))
                return true;
        }

        return false;
    }

    bool FootprintTouchesStrip(GameObject go, BuildFootprint fp, int removeWidth, int removeHeight)
    {
        int sizeX = Mathf.Max(1, fp != null ? fp.sizeX : 1);
        int sizeY = Mathf.Max(1, fp != null ? fp.sizeY : 1);
        int yaw = Mathf.RoundToInt(go.transform.eulerAngles.y / 90f) & 3;
        if (yaw == 1 || yaw == 3)
        {
            int t = sizeX;
            sizeX = sizeY;
            sizeY = t;
        }

        if (TryGetFootprintOriginFromCenter(go.transform.position, sizeX, sizeY, out int ox, out int oy))
        {
            for (int x = ox; x < ox + sizeX; x++)
                for (int y = oy; y < oy + sizeY; y++)
                    if (x < removeWidth || y < removeHeight)
                        return true;
            return false;
        }

        var cols = go.GetComponentsInChildren<Collider>();
        if (cols == null || cols.Length == 0) return false;
        foreach (var col in cols)
        {
            if (col == null || !col.enabled || col.isTrigger) continue;
            WorldToCell(new Vector3(col.bounds.min.x + 0.01f, col.bounds.center.y, col.bounds.min.z + 0.01f), out int minX, out int minY);
            WorldToCell(new Vector3(col.bounds.max.x - 0.01f, col.bounds.center.y, col.bounds.max.z - 0.01f), out int maxX, out int maxY);
            minX = Mathf.Clamp(minX, 0, Width - 1);
            maxX = Mathf.Clamp(maxX, 0, Width - 1);
            minY = Mathf.Clamp(minY, 0, Height - 1);
            maxY = Mathf.Clamp(maxY, 0, Height - 1);
            for (int x = minX; x <= maxX; x++)
                for (int y = minY; y <= maxY; y++)
                    if (x < removeWidth || y < removeHeight)
                        return true;
        }
        return false;
    }

    void ResizeFloorToCells(int cellsW, int cellsH, Vector3 origin)
    {
        if (floor == null) return;

        float worldW = cellsW * cellSize;
        float worldH = cellsH * cellSize;
        float mesh = Mathf.Max(0.01f, floorMeshWorldSize);

        Vector3 scale = floor.localScale;
        floor.localScale = new Vector3(worldW / mesh, scale.y, worldH / mesh);

        // Keep the max-corner fixed in world space; grow toward -X / -Z via new origin
        floor.position = new Vector3(
            origin.x + worldW * 0.5f,
            floor.position.y,
            origin.z + worldH * 0.5f);

    }

    void ResizeCustomerFloorToDepth(int cellsH, Vector3 origin)
    {
        if (customerFloor == null)
        {
            GameObject found = GameObject.Find("CustomerFloor");
            if (found != null) customerFloor = found.transform;
        }
        if (customerFloor == null) return;

        float worldH = cellsH * cellSize;
        float mesh = Mathf.Max(0.01f, floorMeshWorldSize);
        Vector3 scale = customerFloor.localScale;

        // Preserve the authored width and only extend toward world -Z (south).
        customerFloor.localScale = new Vector3(scale.x, scale.y, worldH / mesh);
        customerFloor.position = new Vector3(
            customerFloor.position.x,
            customerFloor.position.y,
            origin.z + worldH * 0.5f);

        int customerWidth = GetFloorCellWidth(customerFloor);
        SyncFloorTextureTiling(customerFloor, customerWidth, cellsH);
    }

    void ResizeDividerCounterToDepth(int cellsH, Vector3 origin, int slotIndexDelta)
    {
        if (dividerCounter == null)
        {
            GameObject found = GameObject.Find("Countertop");
            if (found != null) dividerCounter = found.transform;
        }
        if (dividerCounter == null) return;

        CounterSurface surface = dividerCounter.GetComponent<CounterSurface>();
        if (surface == null) surface = dividerCounter.gameObject.AddComponent<CounterSurface>();
        float worldH = cellsH * cellSize;
        surface.ResizeForKitchenDepth(
            worldH, origin.z + worldH * 0.5f, cellsH, slotIndexDelta);
    }

    int GetFloorCellWidth(Transform targetFloor)
    {
        Renderer renderer = targetFloor != null ? targetFloor.GetComponentInChildren<Renderer>() : null;
        if (renderer == null) return 1;
        return Mathf.Max(1, Mathf.RoundToInt(
            renderer.bounds.size.x / Mathf.Max(0.01f, cellSize)));
    }

    /// <summary>
    /// Sets material tiling to match grid cell counts so the floor pattern keeps a fixed
    /// world size when the plane is scaled (expand/shrink).
    /// No-ops for shaders without a tiled texture (e.g. CheckeredFloor Shader Graph).
    /// </summary>
    public void SyncFloorTextureTiling()
    {
        SyncFloorTextureTiling(floor, Width, Height);
    }

    void SyncFloorTextureTiling(Transform targetFloor, int cellsW, int cellsH)
    {
        if (!syncFloorTextureToGrid || targetFloor == null) return;
        if (cellsW <= 0 || cellsH <= 0) return;

        var renderer = targetFloor.GetComponentInChildren<Renderer>();
        if (renderer == null) return;

        float tilesX = cellsW * Mathf.Max(0.01f, textureTilesPerCell);
        float tilesY = cellsH * Mathf.Max(0.01f, textureTilesPerCell);
        var scale = new Vector2(tilesX, tilesY);

        // Prefer a per-renderer instance so we don't mutate the shared project material permanently.
        var mat = Application.isPlaying ? renderer.material : renderer.sharedMaterial;
        if (mat == null) return;

        // Only touch properties that exist — CheckeredFloor has none of these.
        if (mat.HasProperty("_BaseMap"))
            mat.SetTextureScale("_BaseMap", scale);
        if (mat.HasProperty("_MainTex"))
            mat.SetTextureScale("_MainTex", scale);
        if (mat.HasProperty("_BaseColorMap"))
            mat.SetTextureScale("_BaseColorMap", scale);

        if (mat.HasProperty("_BaseMap_ST"))
        {
            Vector4 st = mat.GetVector("_BaseMap_ST");
            st.x = scale.x;
            st.y = scale.y;
            mat.SetVector("_BaseMap_ST", st);
        }
        if (mat.HasProperty("_MainTex_ST"))
        {
            Vector4 st = mat.GetVector("_MainTex_ST");
            st.x = scale.x;
            st.y = scale.y;
            mat.SetVector("_MainTex_ST", st);
        }
    }

    public Vector3 CellToWorld(int x, int y)
        => Origin + new Vector3((x + 0.5f) * cellSize, 0f, (y + 0.5f) * cellSize);

    /// <summary>Snap any world position to the center of its grid cell (Y kept from Origin / floor).</summary>
    public Vector3 GetCellCenter(Vector3 world)
    {
        if (Nodes == null || Width == 0 || Height == 0)
            return world;
        WorldToCell(world, out int x, out int y);
        x = Mathf.Clamp(x, 0, Width - 1);
        y = Mathf.Clamp(y, 0, Height - 1);
        Vector3 c = CellToWorld(x, y);
        c.y = Origin.y;
        return c;
    }

    /// <summary>True if world XZ is within tolerance of the cell center.</summary>
    public bool IsAtCellCenter(Vector3 world, float tolerance = 0.05f)
    {
        Vector3 c = GetCellCenter(world);
        float dx = world.x - c.x;
        float dz = world.z - c.z;
        return dx * dx + dz * dz <= tolerance * tolerance;
    }

    /// <summary>World position for the center of a multi-cell footprint (so 2x1 objects sit centered over both tiles).</summary>
    public Vector3 GetFootprintCenter(int startX, int startY, int sizeX, int sizeY)
    {
        float cx = startX + sizeX * 0.5f;
        float cy = startY + sizeY * 0.5f;
        return Origin + new Vector3(cx * cellSize, 0f, cy * cellSize);
    }

    public bool WorldToCell(Vector3 world, out int x, out int y)
    {
        x = Mathf.FloorToInt((world.x - Origin.x) / cellSize);
        y = Mathf.FloorToInt((world.z - Origin.z) / cellSize);
        return x >= 0 && y >= 0 && x < Width && y < Height;
    }

    public bool CanPlace(int startX, int startY, int sizeX, int sizeY,
        StationInteractionTiles ignoredHighlightOwner = null)
    {
        for (int x = startX; x < startX + sizeX; x++)
            for (int y = startY; y < startY + sizeY; y++)
            {
                if (x < 0 || y < 0 || x >= Width || y >= Height) return false;
                Node node = Nodes[x, y];
                int ignoredReservations = 0;
                if (ignoredHighlightOwner != null
                    && interactionBuildReservations.TryGetValue(ignoredHighlightOwner,
                        out List<Vector2Int> ignoredCells)
                    && ignoredCells.Contains(new Vector2Int(x, y)))
                    ignoredReservations = 1;
                if (node.occupied
                    || node.interactionBuildReservationCount > ignoredReservations)
                    return false;
            }
        return true;
    }

    /// <summary>
    /// Checks both the station body and its highlighted interaction cells against
    /// existing station bodies and interaction cells.
    /// </summary>
    public bool CanPlaceWithInteractionHighlight(int startX, int startY, int sizeX, int sizeY,
        StationInteractionTiles candidateHighlight, Vector3 candidatePosition,
        Quaternion candidateRotation, StationInteractionTiles ignoredHighlightOwner = null)
    {
        if (!CanPlace(startX, startY, sizeX, sizeY, ignoredHighlightOwner)) return false;
        if (candidateHighlight == null) return true;

        candidateHighlight.grid = this;
        candidateHighlight.GetInteractionPositionsAt(candidatePosition,
            candidateRotation, interactionPositionScratch);
        for (int i = 0; i < interactionPositionScratch.Count; i++)
        {
            if (!WorldToCell(interactionPositionScratch[i], out int x, out int y)) continue;
            bool insideCandidateBody = x >= startX && x < startX + sizeX
                && y >= startY && y < startY + sizeY;
            Node node = Nodes[x, y];
            if (!insideCandidateBody && node.occupied) return false;
            int ignoredReservations = 0;
            if (ignoredHighlightOwner != null
                && interactionBuildReservations.TryGetValue(ignoredHighlightOwner,
                    out List<Vector2Int> ignoredCells)
                && ignoredCells.Contains(new Vector2Int(x, y)))
                ignoredReservations = 1;
            if (node.interactionBuildReservationCount > ignoredReservations)
                return false;
        }
        return true;
    }

    bool suppressGridChanged;

    public void SetOccupied(int startX, int startY, int sizeX, int sizeY, bool occ)
    {
        for (int x = startX; x < startX + sizeX; x++)
            for (int y = startY; y < startY + sizeY; y++)
                Nodes[x, y].occupied = occ;

        if (!suppressGridChanged)
            GridChanged?.Invoke();
    }

    /// <summary>True if the cell is in bounds, walkable, and not occupied by a station/wall.</summary>
    public bool IsWalkable(int x, int y)
    {
        if (Nodes == null || x < 0 || y < 0 || x >= Width || y >= Height) return false;
        var n = Nodes[x, y];
        return n != null && n.walkable && !n.occupied;
    }

    /// <summary>
    /// Measures how far a circular XZ footprint overlaps occupied grid cells.
    /// Employees move by setting their transforms, so their collider cannot stop
    /// them from crossing station footprints unless movement checks this first.
    /// </summary>
    public float MeasureOccupiedCellPenetration(Vector3 worldPosition, float radius)
    {
        if (Nodes == null || Width <= 0 || Height <= 0 || cellSize <= 0f)
            return 0f;

        radius = Mathf.Max(0f, radius);
        int minX = Mathf.Max(0, Mathf.FloorToInt((worldPosition.x - radius - Origin.x) / cellSize));
        int maxX = Mathf.Min(Width - 1, Mathf.FloorToInt((worldPosition.x + radius - Origin.x) / cellSize));
        int minY = Mathf.Max(0, Mathf.FloorToInt((worldPosition.z - radius - Origin.z) / cellSize));
        int maxY = Mathf.Min(Height - 1, Mathf.FloorToInt((worldPosition.z + radius - Origin.z) / cellSize));

        float penetration = 0f;
        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                Node node = Nodes[x, y];
                if (node == null || !node.occupied) continue;

                float minCellX = Origin.x + x * cellSize;
                float maxCellX = minCellX + cellSize;
                float minCellZ = Origin.z + y * cellSize;
                float maxCellZ = minCellZ + cellSize;
                bool insideX = worldPosition.x >= minCellX && worldPosition.x <= maxCellX;
                bool insideZ = worldPosition.z >= minCellZ && worldPosition.z <= maxCellZ;

                float overlap;
                if (insideX && insideZ)
                {
                    float edgeDistance = Mathf.Min(
                        Mathf.Min(worldPosition.x - minCellX, maxCellX - worldPosition.x),
                        Mathf.Min(worldPosition.z - minCellZ, maxCellZ - worldPosition.z));
                    overlap = radius + edgeDistance;
                }
                else
                {
                    float dx = insideX ? 0f : Mathf.Max(minCellX - worldPosition.x, worldPosition.x - maxCellX);
                    float dz = insideZ ? 0f : Mathf.Max(minCellZ - worldPosition.z, worldPosition.z - maxCellZ);
                    overlap = radius - Mathf.Sqrt(dx * dx + dz * dz);
                }

                if (overlap > 0f)
                    penetration += overlap;
            }
        }

        return penetration;
    }

    public void ClearOccupancy()
    {
        if (Nodes == null) return;
        for (int x = 0; x < Width; x++)
            for (int y = 0; y < Height; y++)
            {
                if (Nodes[x, y] == null) continue;
                Nodes[x, y].occupied = false;
                Nodes[x, y].interactionBuildReservationCount = 0;
            }
        interactionBuildReservations.Clear();
    }

    /// <summary>
    /// Rebuild occupied cells from placed stations, footprints, and wall/obstacle colliders in the scene.
    /// </summary>
    public void ResyncOccupancyFromScene()
    {
        if (Nodes == null || Width <= 0 || Height <= 0) return;

        suppressGridChanged = true;
        try
        {
            ClearOccupancy();

            // Placed / footprint objects (stations, equipment).
            var footprints = FindObjectsByType<BuildFootprint>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (var fp in footprints)
            {
                if (fp == null || ShouldIgnoreOccupancyObject(fp.gameObject)) continue;
                MarkObjectFootprint(fp.gameObject, fp);
            }

            // Stations without a footprint still block their collider footprint.
            var stations = FindObjectsByType<StationNode>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (var station in stations)
            {
                if (station == null || ShouldIgnoreOccupancyObject(station.gameObject)) continue;
                if (station.GetComponent<BuildFootprint>() != null) continue;
                MarkColliderOccupancy(station.gameObject);
            }

            // Walls and explicit grid obstacles (by component or name).
            var obstacles = FindObjectsByType<GridObstacle>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (var obstacle in obstacles)
            {
                if (obstacle == null || ShouldIgnoreOccupancyObject(obstacle.gameObject)) continue;
                MarkColliderOccupancy(obstacle.gameObject);
            }

            foreach (var col in FindObjectsByType<Collider>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (col == null || !col.enabled) continue;
                if (col.isTrigger) continue;
                if (ShouldIgnoreOccupancyObject(col.gameObject)) continue;
                if (!IsWallLike(col.gameObject)) continue;
                if (col.GetComponentInParent<GridObstacle>() != null) continue;
                if (col.GetComponentInParent<BuildFootprint>() != null) continue;
                if (col.GetComponentInParent<StationNode>() != null) continue;
                MarkBoundsOccupancy(col.bounds);
            }

            // Keep green stand tiles walkable so workers can path onto them.
            ClearInteractionStandOccupancy();
            RebuildInteractionBuildReservations();
        }
        finally
        {
            suppressGridChanged = false;
            GridChanged?.Invoke();
        }
    }

    void RebuildInteractionBuildReservations()
    {
        var tiles = FindObjectsByType<StationInteractionTiles>(
            FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (StationInteractionTiles tile in tiles)
        {
            if (tile == null || ShouldIgnoreOccupancyObject(tile.gameObject)) continue;
            tile.grid = this;
            ReserveInteractionHighlightForPlacement(tile);
        }
    }

    /// <summary>
    /// Reserves the grid cells covered by this station's visible interaction quads
    /// for building, while leaving those cells walkable for station workers.
    /// </summary>
    public void ReserveInteractionHighlightForPlacement(StationInteractionTiles tiles)
    {
        if (tiles == null || Nodes == null) return;
        ReleaseInteractionHighlightForPlacement(tiles);

        tiles.grid = this;
        List<Vector3> quadPositions = tiles.GetInteractionPositionsFromModel();
        if (quadPositions == null || quadPositions.Count == 0) return;

        var reservedCells = new List<Vector2Int>(quadPositions.Count);
        for (int i = 0; i < quadPositions.Count; i++)
        {
            if (!WorldToCell(quadPositions[i], out int x, out int y)) continue;
            var cell = new Vector2Int(x, y);
            if (reservedCells.Contains(cell)) continue;
            reservedCells.Add(cell);
            Nodes[x, y].interactionBuildReservationCount++;
        }

        if (reservedCells.Count > 0)
            interactionBuildReservations[tiles] = reservedCells;
    }

    /// <summary>Releases a station's highlighted cells while it is being moved.</summary>
    public void ReleaseInteractionHighlightForPlacement(StationInteractionTiles tiles)
    {
        if (tiles == null || !interactionBuildReservations.TryGetValue(tiles,
            out List<Vector2Int> reservedCells)) return;

        for (int i = 0; i < reservedCells.Count; i++)
        {
            Vector2Int cell = reservedCells[i];
            if (cell.x < 0 || cell.y < 0 || cell.x >= Width || cell.y >= Height) continue;
            Node node = Nodes[cell.x, cell.y];
            if (node != null)
                node.interactionBuildReservationCount = Mathf.Max(
                    0, node.interactionBuildReservationCount - 1);
        }
        interactionBuildReservations.Remove(tiles);
    }

    void ClearInteractionStandOccupancy()
    {
        var tiles = FindObjectsByType<StationInteractionTiles>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        foreach (var tile in tiles)
        {
            if (tile == null || ShouldIgnoreOccupancyObject(tile.gameObject)) continue;
            var centers = tile.GetInteractionStandCenters();
            if (centers == null) continue;

            var footprint = tile.GetComponent<BuildFootprint>();
            int sizeX = footprint != null ? Mathf.Max(1, footprint.sizeX) : 0;
            int sizeY = footprint != null ? Mathf.Max(1, footprint.sizeY) : 0;
            int footprintOriginX = 0;
            int footprintOriginY = 0;
            if (footprint != null)
            {
                int yaw = Mathf.RoundToInt(tile.transform.eulerAngles.y / 90f) & 3;
                if (yaw == 1 || yaw == 3)
                {
                    int temp = sizeX;
                    sizeX = sizeY;
                    sizeY = temp;
                }
                if (!TryGetFootprintOriginFromCenter(tile.transform.position, sizeX, sizeY,
                    out footprintOriginX, out footprintOriginY))
                    continue;
            }

            for (int i = 0; i < centers.Count; i++)
            {
                if (!WorldToCell(centers[i], out int x, out int y)) continue;
                if (footprint != null
                    && x >= footprintOriginX && x < footprintOriginX + sizeX
                    && y >= footprintOriginY && y < footprintOriginY + sizeY)
                    continue;
                if (Nodes[x, y] != null)
                    Nodes[x, y].occupied = false;
            }
        }
    }

    public void MarkObjectFootprint(GameObject go, BuildFootprint fp)
    {
        if (go == null || Nodes == null) return;
        if (fp != null) fp.EnsureMatchesPlacedItem();
        int sizeX = Mathf.Max(1, fp != null ? fp.sizeX : 1);
        int sizeY = Mathf.Max(1, fp != null ? fp.sizeY : 1);

        int yaw = Mathf.RoundToInt(go.transform.eulerAngles.y / 90f) & 3;
        if (yaw == 1 || yaw == 3)
        {
            int t = sizeX;
            sizeX = sizeY;
            sizeY = t;
        }

        if (!TryGetFootprintOriginFromCenter(go.transform.position, sizeX, sizeY, out int ox, out int oy))
        {
            MarkColliderOccupancy(go);
            return;
        }

        SetOccupied(ox, oy, sizeX, sizeY, true);
    }

    public bool TryGetFootprintOriginFromCenter(Vector3 worldCenter, int sizeX, int sizeY, out int originX, out int originY)
    {
        originX = 0;
        originY = 0;
        if (Nodes == null || Width <= 0 || Height <= 0) return false;

        float cx = (worldCenter.x - Origin.x) / cellSize;
        float cy = (worldCenter.z - Origin.z) / cellSize;
        originX = Mathf.RoundToInt(cx - sizeX * 0.5f);
        originY = Mathf.RoundToInt(cy - sizeY * 0.5f);
        return originX >= 0 && originY >= 0 && originX + sizeX <= Width && originY + sizeY <= Height;
    }

    public void MarkColliderOccupancy(GameObject go)
    {
        if (go == null) return;
        var cols = go.GetComponentsInChildren<Collider>();
        if (cols == null || cols.Length == 0)
        {
            MarkBoundsOccupancy(new Bounds(go.transform.position, Vector3.one * cellSize));
            return;
        }

        foreach (var col in cols)
        {
            if (col == null || !col.enabled || col.isTrigger) continue;
            MarkBoundsOccupancy(col.bounds);
        }
    }

    public void MarkBoundsOccupancy(Bounds bounds)
    {
        if (Nodes == null) return;

        WorldToCell(new Vector3(bounds.min.x + 0.01f, bounds.center.y, bounds.min.z + 0.01f), out int minX, out int minY);
        WorldToCell(new Vector3(bounds.max.x - 0.01f, bounds.center.y, bounds.max.z - 0.01f), out int maxX, out int maxY);

        if (maxX < 0 || maxY < 0 || minX >= Width || minY >= Height)
            return;

        minX = Mathf.Max(0, minX);
        maxX = Mathf.Min(Width - 1, maxX);
        minY = Mathf.Max(0, minY);
        maxY = Mathf.Min(Height - 1, maxY);

        float pad = cellSize * 0.25f;
        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                if (Nodes[x, y] == null) continue;
                float x0 = Origin.x + x * cellSize;
                float z0 = Origin.z + y * cellSize;
                float overlapX = Mathf.Min(bounds.max.x, x0 + cellSize) - Mathf.Max(bounds.min.x, x0);
                float overlapZ = Mathf.Min(bounds.max.z, z0 + cellSize) - Mathf.Max(bounds.min.z, z0);
                if (overlapX > pad && overlapZ > pad)
                    Nodes[x, y].occupied = true;
            }
        }
    }

    static bool IsWallLike(GameObject go)
    {
        if (go == null) return false;
        string n = go.name;
        return n.StartsWith("Wall", System.StringComparison.OrdinalIgnoreCase)
               || n.IndexOf("Wall", System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    static bool ShouldIgnoreOccupancyObject(GameObject go)
    {
        if (go == null) return true;
        if (!go.activeInHierarchy) return true;
        string n = go.name;
        if (n.IndexOf("Ghost", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (n.IndexOf("Preview", System.StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (go.GetComponentInParent<KitchenEmployee>() != null) return true;
        if (go.GetComponentInParent<CustomerAI>() != null) return true;
        if (go.GetComponentInParent<CounterMountedItem>() != null) return true;
        if (n.StartsWith("Expand_", System.StringComparison.OrdinalIgnoreCase)) return true;
        if (go.transform.parent != null && go.transform.parent.name == "KitchenExpandWalls") return true;
        return false;
    }

    /// <summary>Returns the nearest walkable cell to (cx, cy), including (cx,cy) or a neighbor.</summary>
    public bool FindNearestWalkable(int cx, int cy, out int outX, out int outY)
    {
        return FindNearestWalkable(cx, cy, 0f, out outX, out outY);
    }

    bool FindNearestWalkable(int cx, int cy, float clearanceRadius, out int outX, out int outY,
        IReadOnlyList<RectInt> previewFootprints = null)
    {
        outX = cx;
        outY = cy;
        if (Nodes == null || Width == 0 || Height == 0) return false;
        int px = Mathf.Clamp(cx, 0, Width - 1);
        int py = Mathf.Clamp(cy, 0, Height - 1);
        if (IsWalkableForRadius(px, py, clearanceRadius, previewFootprints)) { outX = px; outY = py; return true; }
        for (int r = 1; r <= Mathf.Max(Width, Height); r++)
        {
            for (int dx = -r; dx <= r; dx++)
                for (int dy = -r; dy <= r; dy++)
                {
                    if (dx != 0 && dy != 0) continue;
                    int nx = px + dx, ny = py + dy;
                    if (nx >= 0 && nx < Width && ny >= 0 && ny < Height
                        && IsWalkableForRadius(nx, ny, clearanceRadius, previewFootprints))
                    {
                        outX = nx; outY = ny;
                        return true;
                    }
                }
        }
        return false;
    }

    bool IsWalkableForRadius(int x, int y, float clearanceRadius, IReadOnlyList<RectInt> previewFootprints)
    {
        if (!IsWalkable(x, y)) return false;
        if (previewFootprints != null)
        {
            var cell = new Vector2Int(x, y);
            for (int i = 0; i < previewFootprints.Count; i++)
                if (previewFootprints[i].Contains(cell)) return false;
        }
        if (clearanceRadius <= 0f) return true;
        return MeasureOccupiedCellPenetration(CellToWorld(x, y), clearanceRadius) <= 0.001f;
    }

    /// <summary>
    /// Path from the current position to a target using walkable cells. When a
    /// clearance radius is supplied, the whole employee footprint must also fit
    /// at every route cell. Returns cell-center world positions.
    /// </summary>
    public List<Vector3> GetPath(Vector3 fromWorld, Vector3 toWorld, float clearanceRadius = 0f)
    {
        var result = new List<Vector3>();
        GetPath(fromWorld, toWorld, clearanceRadius, result);
        return result;
    }

    /// <summary>Fills a caller-owned list to avoid allocating a route per request.</summary>
    public void GetPath(Vector3 fromWorld, Vector3 toWorld, float clearanceRadius,
        List<Vector3> result)
    {
        if (result == null) return;
        GetPath(fromWorld, toWorld, clearanceRadius, null, result);
    }

    // Build releases the old footprint during a move. Treat its new cells as
    // blocked for this overlay only, without changing occupancy or simulation.
    internal List<Vector3> GetPreviewPath(Vector3 fromWorld, Vector3 toWorld,
        IReadOnlyList<RectInt> previewFootprints)
    {
        var result = new List<Vector3>();
        GetPath(fromWorld, toWorld, 0f, previewFootprints, result);
        return result;
    }

    void GetPath(Vector3 fromWorld, Vector3 toWorld, float clearanceRadius,
        IReadOnlyList<RectInt> previewFootprints, List<Vector3> result)
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { GetPathInternal(fromWorld, toWorld, clearanceRadius, previewFootprints, result); }
        finally
        {
            if (pathTimingFrame != Time.frameCount)
            {
                pathTimingFrame = Time.frameCount;
                pathTimingMs = 0;
                pathTimingCalls = 0;
            }
            pathTimingCalls++;
            pathTimingMs += (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0
                / System.Diagnostics.Stopwatch.Frequency;
            if (pathTimingMs >= 12 && Time.realtimeSinceStartup >= nextPathTimingReport)
            {
                nextPathTimingReport = Time.realtimeSinceStartup + 5f;
                Debug.Log($"[Performance] Pathfinding: {pathTimingMs:F1} ms across {pathTimingCalls} calls this frame. Grid {Width}x{Height}.");
            }
        }
#else
        GetPathInternal(fromWorld, toWorld, clearanceRadius, previewFootprints, result);
#endif
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    static int pathTimingFrame = -1, pathTimingCalls;
    static double pathTimingMs;
    static float nextPathTimingReport;
#endif

    void GetPathInternal(Vector3 fromWorld, Vector3 toWorld, float clearanceRadius,
        IReadOnlyList<RectInt> previewFootprints, List<Vector3> result)
    {
        result.Clear();
        if (Nodes == null || Width == 0 || Height == 0) return;

        WorldToCell(fromWorld, out int sx, out int sy);
        WorldToCell(toWorld, out int tx, out int ty);
        sx = Mathf.Clamp(sx, 0, Width - 1);
        sy = Mathf.Clamp(sy, 0, Height - 1);
        if (!FindNearestWalkable(tx, ty, clearanceRadius, out int gx, out int gy,
            previewFootprints)) return;
        if (!IsWalkableForRadius(sx, sy, clearanceRadius, previewFootprints)
            && !FindNearestWalkable(sx, sy, clearanceRadius, out sx, out sy,
                previewFootprints)) return;

        // Already on the goal cell — still return that cell center so the worker can snap to it
        if (sx == gx && sy == gy)
        {
            result.Add(CellToWorld(gx, gy));
            return;
        }

        var open = pathOpen;
        var closed = pathClosed;
        var parent = pathParent;
        var bestG = pathBestG;
        open.Clear();
        closed.Clear();
        parent.Clear();
        bestG.Clear();
        bestG[(sx, sy)] = 0f;
        open.Add((sx, sy, 0f, Heuristic(sx, sy, gx, gy)));

        while (open.Count > 0)
        {
            // A* repeatedly needs the lowest-f entry. Scanning this small grid
            // frontier is faster than sorting the full list at every expansion.
            int bestOpenIndex = 0;
            for (int i = 1; i < open.Count; i++)
                if (open[i].f < open[bestOpenIndex].f)
                    bestOpenIndex = i;
            var cur = open[bestOpenIndex];
            int lastOpenIndex = open.Count - 1;
            open[bestOpenIndex] = open[lastOpenIndex];
            open.RemoveAt(lastOpenIndex);
            if (closed.Contains((cur.x, cur.y))) continue;
            if (bestG.TryGetValue((cur.x, cur.y), out float knownG) && cur.g > knownG + 0.0001f)
                continue;
            closed.Add((cur.x, cur.y));

            if (cur.x == gx && cur.y == gy)
            {
                var path = pathCells;
                path.Clear();
                var p = (cur.x, cur.y);
                while (parent.TryGetValue(p, out var prev))
                {
                    path.Add(p);
                    p = prev;
                }
                path.Add((sx, sy));
                path.Reverse();
                SimplifyPathInPlace(path);
                foreach (var c in path)
                    result.Add(CellToWorld(c.Item1, c.Item2));
                return;
            }

            // Iterate the fixed neighbor set directly. The previous iterator method
            // allocated an enumerator for every node expanded by every path query.
            for (int neighborIndex = 0; neighborIndex < 4; neighborIndex++)
            {
                int dx = neighborIndex == 0 ? 1 : neighborIndex == 1 ? -1 : 0;
                int dy = neighborIndex == 2 ? 1 : neighborIndex == 3 ? -1 : 0;
                int nx = cur.x + dx;
                int ny = cur.y + dy;
                if (nx < 0 || nx >= Width || ny < 0 || ny >= Height) continue;
                if (!IsWalkableForRadius(nx, ny, clearanceRadius, previewFootprints)
                    || closed.Contains((nx, ny))) continue;
                float g = cur.g + 1f;
                if (bestG.TryGetValue((nx, ny), out float priorG) && g >= priorG - 0.0001f)
                    continue;
                bestG[(nx, ny)] = g;
                float f = g + Heuristic(nx, ny, gx, gy);
                open.Add((nx, ny, g, f));
                parent[(nx, ny)] = (cur.x, cur.y);
            }
        }
    }

    static float Heuristic(int x, int y, int gx, int gy)
    {
        int dx = Mathf.Abs(x - gx);
        int dy = Mathf.Abs(y - gy);
        return dx + dy;
    }

    static void SimplifyPathInPlace(List<(int x, int y)> path)
    {
        if (path == null || path.Count <= 2) return;
        int writeIndex = 1;
        for (int i = 1; i < path.Count - 1; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            var c = path[i + 1];
            int abX = System.Math.Sign(b.x - a.x);
            int abY = System.Math.Sign(b.y - a.y);
            int bcX = System.Math.Sign(c.x - b.x);
            int bcY = System.Math.Sign(c.y - b.y);
            if (abX != bcX || abY != bcY)
                path[writeIndex++] = b;
        }
        path[writeIndex++] = path[path.Count - 1];
        if (writeIndex < path.Count)
            path.RemoveRange(writeIndex, path.Count - writeIndex);
    }

    void OnDrawGizmos()
    {
        if (!drawGizmos || Nodes == null) return;

        for (int x = 0; x < Width; x++)
            for (int y = 0; y < Height; y++)
            {
                var n = Nodes[x, y];
                bool blocked = n == null || !n.walkable || n.occupied;
                Gizmos.color = blocked ? new Color(1f, 0.2f, 0.2f, 0.5f) : new Color(0.7f, 0.7f, 0.7f, 0.35f);
                Gizmos.DrawCube(n.world + Vector3.up * 0.02f, new Vector3(cellSize * 0.95f, 0.02f, cellSize * 0.95f));
            }
    }
}

public class Node
{
    public int x, y;
    public Vector3 world;
    public bool walkable = true;
    public bool occupied = false;
    public int interactionBuildReservationCount = 0;

    public Node(int x, int y, Vector3 world)
    {
        this.x = x;
        this.y = y;
        this.world = world;
    }
}
