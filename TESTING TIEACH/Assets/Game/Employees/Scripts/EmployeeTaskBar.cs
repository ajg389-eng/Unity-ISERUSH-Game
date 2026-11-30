using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Shows a world-space progress bar above the employee's head while they work at a station.
/// Add to the same GameObject as KitchenEmployee (or ensure it can find KitchenEmployee in parent).
/// </summary>
public class EmployeeTaskBar : MonoBehaviour
{
    static Sprite sharedPixelSprite;
    static Camera sharedMainCamera;
    static int mainCameraLookupFrame = -1;

    public Vector3 offset = new Vector3(0f, 2f, 0f);
    public float scale = 0.02f;
    public float width = 1.2f;
    public float height = 0.15f;
    public Color backgroundColor = new Color(0.2f, 0.2f, 0.2f, 0.9f);
    public Color fillColor = new Color(0.2f, 0.7f, 0.3f, 0.95f);

    KitchenEmployee employee;
    GameObject barRoot;
    Image fillImage;
    RectTransform fillRect;
    bool barVisible;
    float displayedProgress = -1f;

    void Start()
    {
        employee = GetComponent<KitchenEmployee>();
        if (employee == null) employee = GetComponentInParent<KitchenEmployee>();
        if (employee == null) return;

        CreateBar();
    }

    void CreateBar()
    {
        if (barRoot != null) return;

        barRoot = new GameObject("TaskBar");
        barRoot.transform.SetParent(transform);
        barRoot.transform.localPosition = offset;
        barRoot.transform.localRotation = Quaternion.identity;
        barRoot.transform.localScale = Vector3.one;

        var canvas = barRoot.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var rt = barRoot.GetComponent<RectTransform>();
        if (rt == null) rt = barRoot.AddComponent<RectTransform>();
        rt.sizeDelta = new Vector2(width / scale, height / scale);
        rt.localScale = Vector3.one * scale;
        barRoot.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 10f;

        var bgGo = new GameObject("Background");
        bgGo.transform.SetParent(barRoot.transform, false);
        var bgRect = bgGo.AddComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;
        var bgImage = bgGo.AddComponent<Image>();
        bgImage.color = backgroundColor;
        bgImage.sprite = CreatePixelSprite();

        var fillGo = new GameObject("Fill");
        fillGo.transform.SetParent(barRoot.transform, false);
        fillRect = fillGo.AddComponent<RectTransform>();
        fillRect.anchorMin = Vector2.zero;
        fillRect.anchorMax = new Vector2(0f, 1f);
        fillRect.offsetMin = Vector2.zero;
        fillRect.offsetMax = Vector2.zero;
        fillRect.pivot = new Vector2(0f, 0.5f);
        fillImage = fillGo.AddComponent<Image>();
        fillImage.color = fillColor;
        fillImage.sprite = CreatePixelSprite();

        barRoot.SetActive(false);
    }

    static Sprite CreatePixelSprite()
    {
        if (sharedPixelSprite != null) return sharedPixelSprite;
        var tex = new Texture2D(1, 1);
        tex.SetPixel(0, 0, Color.white);
        tex.Apply();
        sharedPixelSprite = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f));
        return sharedPixelSprite;
    }

    void LateUpdate()
    {
        if (employee == null || barRoot == null || fillImage == null) return;

        Transform rootTransform = barRoot.transform;
        if (rootTransform.localPosition != offset)
            rootTransform.localPosition = offset;

        // Multiple employee bars share one main-camera lookup per frame.
        if (mainCameraLookupFrame != Time.frameCount)
        {
            mainCameraLookupFrame = Time.frameCount;
            sharedMainCamera = Camera.main;
        }
        if (sharedMainCamera != null && rootTransform.forward != sharedMainCamera.transform.forward)
            rootTransform.forward = sharedMainCamera.transform.forward;

        bool shouldShow = employee.ShowTaskBar;
        if (barVisible != shouldShow)
        {
            barVisible = shouldShow;
            barRoot.SetActive(shouldShow);
        }
        if (shouldShow)
        {
            float p = Mathf.Clamp01(employee.TaskProgress);
            if (fillRect != null && Mathf.Abs(p - displayedProgress) > 0.0001f)
            {
                fillRect.anchorMax = new Vector2(p, 1f);
                fillRect.offsetMax = Vector2.zero;
                displayedProgress = p;
            }
        }
    }
}
