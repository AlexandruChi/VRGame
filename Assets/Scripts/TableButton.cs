using UnityEngine;
using UnityEngine.Events;

// One table button, made by ShapeSorterGame (don't add it by hand). When it is poked (Meta Interaction SDK's
// PokeInteractable on the same object), it runs its entry's "On Pressed" in ShapeSorterGame and the cap sinks
// while the finger holds it down.
public class TableButton : MonoBehaviour
{
    public ShapeSorterGame owner;
    public int index;
    public Transform cap;
    [Tooltip("How far the cap sinks while pressed.")]
    public float travel = 0.004f;

    Vector3 capUp;
    bool down;

    void Awake()
    {
        if (cap != null) capUp = cap.localPosition;
        // InteractableUnityEventWrapper.WhenSelect / WhenUnselect, found by name so this compiles without the SDK.
        foreach (var c in GetComponents<MonoBehaviour>())
        {
            if (c == null || c.GetType().FullName != "Oculus.Interaction.InteractableUnityEventWrapper") continue;
            (c.GetType().GetProperty("WhenSelect")?.GetValue(c) as UnityEvent)?.AddListener(Press);
            (c.GetType().GetProperty("WhenUnselect")?.GetValue(c) as UnityEvent)?.AddListener(Release);
        }
    }

    // Also usable from code, or right-click the component in Play mode to test it without a headset.
    [ContextMenu("Press")]
    public void Press()
    {
        down = true;
        if (cap != null) cap.localPosition = capUp - Vector3.up * travel;
        if (owner != null) owner.PressButton(index);
        CancelInvoke(nameof(ReleaseIfTest));
        Invoke(nameof(ReleaseIfTest), 0.2f);
    }

    public void Release()
    {
        down = false;
        if (cap != null) cap.localPosition = capUp;
    }

    // A press from the context menu has no finger to let go, so pop back up by itself.
    void ReleaseIfTest()
    {
        if (down && !IsSelected()) Release();
    }

    bool IsSelected()
    {
        foreach (var c in GetComponents<MonoBehaviour>())
            if (c != null && c.GetType().FullName == "Oculus.Interaction.PokeInteractable")
                return c.GetType().GetProperty("State")?.GetValue(c)?.ToString() == "Select";
        return false;
    }
}
