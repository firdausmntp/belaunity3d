using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Vuforia;

public sealed class MarkerlessPlacement : MonoBehaviour
{
    [SerializeField] private PlaneFinderBehaviour planeFinder;
    [SerializeField] private ContentPositioningBehaviour positioning;
    [SerializeField] private Text info;

    private string description;
    private bool hasDetectedSurface;
    private bool receivedHit;
    private bool placed;

    private void Awake()
    {
        description = info.text;
        info.text = "Arahkan kamera ke lantai atau meja.";
    }

    private void OnEnable()
    {
        planeFinder.OnAutomaticHitTest.AddListener(ShowPlacementPrompt);
        planeFinder.OnInteractiveHitTest.AddListener(RecordHit);
        positioning.OnContentPlaced.AddListener(ShowDescription);
    }

    private void OnDisable()
    {
        planeFinder.OnAutomaticHitTest.RemoveListener(ShowPlacementPrompt);
        planeFinder.OnInteractiveHitTest.RemoveListener(RecordHit);
        positioning.OnContentPlaced.RemoveListener(ShowDescription);
    }

    private void Update()
    {
        var touchscreen = Touchscreen.current;
        var touched = touchscreen != null
            ? touchscreen.primaryTouch.press.wasPressedThisFrame
            : Mouse.current?.leftButton.wasPressedThisFrame == true;

        if (!touched)
            return;

        receivedHit = false;
        planeFinder.PerformHitTest(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f));

        if (!placed)
        {
            info.text = receivedHit
                ? "Tahan HP stabil, lalu sentuh layar lagi untuk menempatkan model."
                : "Arahkan indikator ke permukaan datar, lalu sentuh layar lagi.";
        }
    }

    private void ShowPlacementPrompt(HitTestResult hit)
    {
        if (hit == null || hasDetectedSurface || placed)
            return;

        hasDetectedSurface = true;
        info.text = "Permukaan terdeteksi. Sentuh layar untuk menempatkan model.";
    }

    private void RecordHit(HitTestResult hit)
    {
        receivedHit = hit != null;
    }

    private void ShowDescription(GameObject stage)
    {
        placed = true;
        info.text = description;
    }
}
