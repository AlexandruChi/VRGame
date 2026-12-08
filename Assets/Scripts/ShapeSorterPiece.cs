using System;
using System.Reflection;
using UnityEngine;

public enum ShapeKind
{
    Circle, Square, Triangle, Star, Hexagon, Cross, Pentagon, Rectangle, Diamond, HalfCircle,
    Heart, Crescent, FourStar, Arch, Oval, Trapezoid, Octagon, Kite, Arrow, House,
}

// A loose 7 cm shape: a normal physics object you can grab and throw with Meta Interaction SDK
// (the SDK's default grab: kinematic while held). ShapeSorterGame does the game logic.
[RequireComponent(typeof(Rigidbody))]
public class ShapeSorterPiece : MonoBehaviour
{
    public ShapeKind kind;

    [NonSerialized] public ShapeSorterGame.Hole fitted; // hole it sits in, if any
    [NonSerialized] public float outsideTime;           // seconds spent off the game board
    [NonSerialized] public float snapTime = -1f;        // snap progress (seconds), -1 = not snapping
    [NonSerialized] public Vector3 snapFromPos, snapToPos;
    [NonSerialized] public Quaternion snapFromRot, snapToRot;
    [NonSerialized] public bool inside;                 // volume check after the snap passed (all of it in the hole)

    public Rigidbody Body { get; private set; }
    public Renderer Rend { get; private set; }
    Component grabbable;
    PropertyInfo grabCount;

    void Awake()
    {
        Body = GetComponent<Rigidbody>();
        Rend = GetComponent<Renderer>();
        var t = GrabbableType;
        if (t != null)
        {
            grabbable = GetComponent(t);
            grabCount = t.GetProperty("SelectingPointsCount");
        }
    }

    public bool IsHeld => grabbable != null && grabCount != null && (int)grabCount.GetValue(grabbable) > 0;

    void FixedUpdate()
    {
        // The grab restores "kinematic" when let go if it was fitted before; loose shapes always use physics.
        if (fitted == null && !IsHeld && Body.isKinematic) Body.isKinematic = false;
    }

    // ------------------------------------------------------------------ Meta Interaction SDK setup
    // Same parts as Interaction SDK > Add Grab Interaction: Grabbable on the shape and a child
    // "ISDK_HandGrabInteraction" with HandGrabInteractable (hands) and GrabInteractable (controllers).
    // Found by name so this compiles without the SDK's assemblies being referenced.

    static Type GrabbableType => Type.GetType("Oculus.Interaction.Grabbable, Oculus.Interaction");

    // Call while the GameObject is inactive, after its Rigidbody and colliders are added.
    public static void MakeGrabbable(GameObject go)
    {
        var grabbableType = GrabbableType;
        if (grabbableType == null)
        {
            Debug.LogWarning("[ShapeSorter] Meta Interaction SDK not found: shapes can't be grabbed.");
            return;
        }
        var rb = go.GetComponent<Rigidbody>();
        var grabbable = go.AddComponent(grabbableType);
        SetField(grabbable, "_rigidbody", rb);
        SetField(grabbable, "_throwWhenUnselected", true);
        SetField(grabbable, "_kinematicWhileSelected", true);

        var child = new GameObject("ISDK_HandGrabInteraction");
        child.transform.SetParent(go.transform, false);
        foreach (var name in new[] { "Oculus.Interaction.HandGrab.HandGrabInteractable, Oculus.Interaction",
                                     "Oculus.Interaction.GrabInteractable, Oculus.Interaction" })
        {
            var t = Type.GetType(name);
            if (t == null) continue;
            var c = child.AddComponent(t);
            SetField(c, "_rigidbody", rb);
            SetField(c, "_pointableElement", grabbable);
        }
    }

    static bool SetField(object target, string name, object value)
    {
        for (var t = target.GetType(); t != null; t = t.BaseType)
        {
            var f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f == null) continue;
            if (!f.FieldType.IsInstanceOfType(value)) return false;
            f.SetValue(target, value);
            return true;
        }
        return false;
    }
}
