using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Vuforia;

public sealed class MarkerlessPlacement : MonoBehaviour
{
    [SerializeField] private PlaneFinderBehaviour planeFinder;
    [SerializeField] private ContentPositioningBehaviour positioning;
    [SerializeField] private Text info;

    private readonly List<RaycastResult> uiHits = new List<RaycastResult>();
    private VuforiaApplication vuforiaApp;
    private DevicePoseBehaviour devicePose;
    private HitTestResult lastAutomaticHit;
    private string description;
    private float lastHitTime;
    private bool hasDetectedSurface;
    private bool receivedHit;
    private bool placed;
    private bool fallbackMode;
    private bool vuforiaInitialized;

    private void Awake()
    {
        if (info != null)
        {
            description = info.text;
            SetInfo("Menyiapkan sensor AR…");
        }
    }

    private void OnEnable()
    {
        if (planeFinder != null)
        {
            planeFinder.OnAutomaticHitTest.AddListener(ShowPlacementPrompt);
            planeFinder.OnInteractiveHitTest.AddListener(RecordHit);
        }

        if (positioning != null)
            positioning.OnContentPlaced.AddListener(ShowDescription);

        vuforiaApp = VuforiaApplication.Instance;
        if (vuforiaApp != null)
        {
            vuforiaApp.OnVuforiaStarted += InitializeVuforia;
            if (vuforiaApp.IsRunning)
                InitializeVuforia();
        }
    }

    private void OnDisable()
    {
        if (planeFinder != null)
        {
            planeFinder.OnAutomaticHitTest.RemoveListener(ShowPlacementPrompt);
            planeFinder.OnInteractiveHitTest.RemoveListener(RecordHit);
        }

        if (positioning != null)
            positioning.OnContentPlaced.RemoveListener(ShowDescription);

        if (vuforiaApp != null)
            vuforiaApp.OnVuforiaStarted -= InitializeVuforia;

        if (devicePose != null)
        {
            devicePose.OnTargetStatusChanged -= OnDevicePoseStatusChanged;
            devicePose = null;
        }

        vuforiaInitialized = false;
    }

    private void InitializeVuforia()
    {
        if (vuforiaInitialized)
            return;

        var behaviour = VuforiaBehaviour.Instance;
        if (behaviour == null || behaviour.World == null)
        {
            SetInfo("Menunggu kamera Vuforia siap…");
            return;
        }

        vuforiaInitialized = true;

        if (!behaviour.World.AnchorsSupported)
        {
            fallbackMode = true;
            var provider = VuforiaRuntimeUtilities.GetActiveFusionProvider();
            SetInfo($"ARCore tidak aktif ({provider}). Sentuh layar untuk menempatkan model.");
            return;
        }

        fallbackMode = false;
        devicePose = behaviour.DevicePoseBehaviour;
        if (devicePose != null)
        {
            if (!devicePose.enabled)
                devicePose.enabled = true;
            devicePose.OnTargetStatusChanged += OnDevicePoseStatusChanged;
            UpdateTrackingPrompt(devicePose.TargetStatus);
        }
        else
        {
            SetInfo("Gerakkan kamera perlahan ke lantai atau meja bertekstur.");
        }
    }

    private void OnDevicePoseStatusChanged(ObserverBehaviour observer, TargetStatus status)
    {
        if (!placed && !hasDetectedSurface)
            UpdateTrackingPrompt(status);
    }

    private void UpdateTrackingPrompt(TargetStatus status)
    {
        if (placed || fallbackMode)
            return;

        if (status.Status == Status.TRACKED || status.Status == Status.EXTENDED_TRACKED)
        {
            SetInfo("Arahkan kamera ke lantai atau meja datar yang bertekstur.");
            return;
        }

        switch (status.StatusInfo)
        {
            case StatusInfo.INITIALIZING:
                SetInfo("Menyiapkan sensor AR. Gerakkan kamera perlahan.");
                break;
            case StatusInfo.EXCESSIVE_MOTION:
                SetInfo("Gerakkan kamera lebih pelan.");
                break;
            case StatusInfo.INSUFFICIENT_LIGHT:
                SetInfo("Cahaya terlalu redup. Pindah ke area lebih terang.");
                break;
            case StatusInfo.INSUFFICIENT_FEATURES:
                SetInfo("Permukaan terlalu polos/mengkilap. Arahkan ke bidang bertekstur.");
                break;
            default:
                SetInfo("Mencari permukaan datar. Gerakkan kamera perlahan.");
                break;
        }
    }

    private void Update()
    {
        if (!fallbackMode && !placed && hasDetectedSurface && Time.unscaledTime - lastHitTime > 0.8f)
        {
            hasDetectedSurface = false;
            if (devicePose != null)
                UpdateTrackingPrompt(devicePose.TargetStatus);
        }

        if (!TryGetTapPosition(out var tapPosition))
            return;

        if (IsPointerOverControl(tapPosition))
            return;

        if (fallbackMode)
        {
            PlaceInFallbackMode();
            return;
        }

        if (planeFinder == null || positioning == null)
            return;

        receivedHit = false;
        planeFinder.PerformHitTest(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));

        if (!placed && !receivedHit && lastAutomaticHit != null && Time.unscaledTime - lastHitTime <= 0.8f)
            positioning.PositionContentAtPlaneAnchor(lastAutomaticHit);

        if (!placed)
        {
            SetInfo(receivedHit
                ? "Tahan HP stabil, lalu sentuh layar lagi untuk menempatkan model."
                : "Permukaan belum terdeteksi. Gerakkan kamera perlahan ke lantai/meja bertekstur.");
        }
    }

    private static bool TryGetTapPosition(out Vector2 position)
    {
        var touchscreen = Touchscreen.current;
        if (touchscreen != null)
        {
            if (touchscreen.primaryTouch.press.wasPressedThisFrame)
            {
                position = touchscreen.primaryTouch.position.ReadValue();
                return true;
            }

            position = Vector2.zero;
            return false;
        }

        var mouse = Mouse.current;
        if (mouse != null && mouse.leftButton.wasPressedThisFrame)
        {
            position = mouse.position.ReadValue();
            return true;
        }

        position = Vector2.zero;
        return false;
    }

    private bool IsPointerOverControl(Vector2 screenPosition)
    {
        var eventSystem = EventSystem.current;
        if (eventSystem == null)
            return false;

        uiHits.Clear();
        var pointer = new PointerEventData(eventSystem) { position = screenPosition };
        eventSystem.RaycastAll(pointer, uiHits);
        for (int i = 0; i < uiHits.Count; i++)
        {
            if (uiHits[i].gameObject != null && uiHits[i].gameObject.GetComponentInParent<Selectable>() != null)
                return true;
        }

        return false;
    }

    private void PlaceInFallbackMode()
    {
        var stage = positioning != null ? positioning.AnchorStage : null;
        var cam = Camera.main;
        if (stage == null || cam == null)
            return;

        var observerHandler = stage.GetComponent<DefaultObserverEventHandler>();
        if (observerHandler != null)
            observerHandler.enabled = false;
        stage.enabled = false;

        var renderers = stage.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            bool isEditorPreview = renderers[i].name.IndexOf("GroundPlaneReference", System.StringComparison.OrdinalIgnoreCase) >= 0;
            renderers[i].enabled = !isEditorPreview;
        }

        var colliders = stage.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
            colliders[i].enabled = true;

        var camTransform = cam.transform;
        var flatForward = Vector3.ProjectOnPlane(camTransform.forward, Vector3.up);
        if (flatForward.sqrMagnitude < 0.001f)
            flatForward = Vector3.ProjectOnPlane(camTransform.up, Vector3.up);
        if (flatForward.sqrMagnitude < 0.001f)
            flatForward = Vector3.forward;
        flatForward.Normalize();

        var virtualGround = new Plane(Vector3.up, camTransform.position + Vector3.down * 0.85f);
        var ray = new Ray(camTransform.position, camTransform.forward);
        Vector3 targetPosition;
        if (virtualGround.Raycast(ray, out float enter) && enter >= 0.5f && enter <= 2.2f)
            targetPosition = ray.GetPoint(enter);
        else
            targetPosition = camTransform.position + flatForward * 1.1f + Vector3.down * 0.35f;

        stage.transform.position = targetPosition;
        stage.transform.rotation = Quaternion.LookRotation(-flatForward, Vector3.up);
        ShowDescription(stage.gameObject);
    }

    private void ShowPlacementPrompt(HitTestResult hit)
    {
        if (hit == null)
            return;

        lastAutomaticHit = hit;
        lastHitTime = Time.unscaledTime;

        if (placed)
            return;

        hasDetectedSurface = true;
        SetInfo("Permukaan terdeteksi. Sentuh layar untuk menempatkan model.");
    }

    private void RecordHit(HitTestResult hit)
    {
        receivedHit = hit != null;
    }

    private void ShowDescription(GameObject stage)
    {
        placed = true;
        SetInfo(description);
    }

    private void SetInfo(string message)
    {
        if (info != null)
            info.text = message;
    }
}
