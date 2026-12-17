using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace TapTapCat;

public partial class AccessoryEditor : Canvas
{
    private CatSprite? preview;
    private CatAccessory accessory;
    private AccessoryPlacement placement;
    private Thumb? dragHandle;
    private AccessoryPlacement dragStartPlacement;
    private Point dragStart;
    private GeneralTransform? dragCoordinates;

    internal event Action<AccessoryPlacement>? PlacementChanged;

    public AccessoryEditor()
    {
        InitializeComponent();
        foreach (var handle in new[] { MoveHandle, RotateHandle, SizeHandle })
        {
            handle.DragStarted += (_, _) => BeginDrag(handle, Mouse.GetPosition(this));
            handle.DragDelta += (_, _) => UpdateDrag(Mouse.GetPosition(this));
            handle.DragCompleted += (_, e) => EndDrag(e.Canceled);
        }
        Loaded += (_, _) => PositionHandles();
        SizeChanged += (_, _) => PositionHandles();
    }

    internal void Attach(CatSprite sprite, CatAccessory selected, AccessoryPlacement value, bool editable)
    {
        EndDrag(canceled: false);
        preview = sprite;
        accessory = selected;
        placement = value;
        Visibility = editable && selected != CatAccessory.None ? Visibility.Visible : Visibility.Collapsed;
        RefreshHandles();
    }

    internal void RefreshHandles()
    {
        if (Visibility == Visibility.Visible)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PositionHandles);
    }

    private void BeginDrag(Thumb handle, Point pointer)
    {
        dragCoordinates = preview!.AccessoryCoordinates(this).Inverse;
        if (dragCoordinates is null)
            return;

        dragHandle = handle;
        dragStartPlacement = placement;
        dragStart = dragCoordinates.Transform(pointer);
    }

    private void UpdateDrag(Point pointer)
    {
        if (dragHandle is null || dragCoordinates is null)
            return;

        Point current = dragCoordinates.Transform(pointer);
        var center = new Point(dragStartPlacement.X, dragStartPlacement.Y);
        Vector startVector = dragStart - center;
        Vector currentVector = current - center;
        var value = dragStartPlacement;

        if (dragHandle == MoveHandle)
        {
            Vector displacement = current - dragStart;
            value = value with { X = value.X + displacement.X, Y = value.Y + displacement.Y };
        }
        else if (startVector.Length > 0.1)
        {
            if (dragHandle == RotateHandle && currentVector.Length > 0.1)
                value = value with { Angle = value.Angle + Vector.AngleBetween(startVector, currentVector) };
            else if (dragHandle == SizeHandle)
                value = value with { Scale = value.Scale * Math.Max(0.01, currentVector.Length / startVector.Length) };
        }

        SetPlacement(value.Normalize(accessory));
    }

    private void EndDrag(bool canceled)
    {
        if (canceled && dragHandle is not null)
            SetPlacement(dragStartPlacement);
        dragHandle = null;
        dragCoordinates = null;
    }

    private void SetPlacement(AccessoryPlacement value)
    {
        if (placement == value)
            return;

        placement = value;
        preview!.ApplyAccessoryPlacement(accessory, placement);
        PositionHandles();
        PlacementChanged?.Invoke(placement);
    }

    private void PositionHandles()
    {
        if (!IsLoaded || !IsVisible || ActualWidth < 20 || ActualHeight < 20 || preview is null)
            return;

        var center = new Point(placement.X, placement.Y);
        Vector radius = accessory == CatAccessory.Hat ? new(25, 16) : new(21, 13);
        radius *= placement.Scale;
        var bounds = new Rect(center - radius, center + radius);
        var rotation = new RotateTransform(placement.Angle, center.X, center.Y);
        Rect display = preview.AccessoryCoordinates(this).TransformBounds(rotation.TransformBounds(bounds));

        SetLeft(Outline, display.Left);
        SetTop(Outline, display.Top);
        Outline.Width = display.Width;
        Outline.Height = display.Height;
        SetLeft(MoveHandle, display.Left);
        SetTop(MoveHandle, display.Top);
        MoveHandle.Width = display.Width;
        MoveHandle.Height = display.Height;

        var rotate = PositionGrip(RotateHandle, display.Left + display.Width / 2, display.Top - 12);
        RotationStem.X1 = rotate.X;
        RotationStem.Y1 = rotate.Y;
        RotationStem.X2 = rotate.X;
        RotationStem.Y2 = display.Top;
        PositionGrip(SizeHandle, display.Right, display.Bottom);
    }

    private Point PositionGrip(Thumb handle, double x, double y)
    {
        x = Math.Clamp(x, 9, ActualWidth - 9);
        y = Math.Clamp(y, 9, ActualHeight - 9);
        SetLeft(handle, x - handle.Width / 2);
        SetTop(handle, y - handle.Height / 2);
        return new Point(x, y);
    }
}
