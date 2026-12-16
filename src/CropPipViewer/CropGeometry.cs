using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CropPipViewer;

// Source-relative operands remain editable/reproducible and are never flattened into a screenshot.
internal static class CropGeometry
{
    public static Geometry Shape(CropShape shape, Rect rect)
    {
        if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return Geometry.Empty;
        if (shape == CropShape.Circle) return new EllipseGeometry(rect);
        if (shape != CropShape.Diamond) return new RectangleGeometry(rect);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(rect.X + rect.Width / 2, rect.Y), true, true);
            c.LineTo(new Point(rect.Right, rect.Y + rect.Height / 2), true, false);
            c.LineTo(new Point(rect.X + rect.Width / 2, rect.Bottom), true, false);
            c.LineTo(new Point(rect.X, rect.Y + rect.Height / 2), true, false);
        }
        return g;
    }

    public static Geometry Mask(CropMaskPart[] parts, CropShape shape, Rect bounds)
    {
        if (parts.Length == 0) return Shape(shape, bounds);
        Geometry? result = null;
        foreach (var part in parts)
        {
            if (part.Width <= 0 || part.Height <= 0) continue;
            var next = Shape(part.Shape, new Rect(bounds.X + part.X, bounds.Y + part.Y, part.Width, part.Height));
            result = result == null ? next : Geometry.Combine(result, next, part.Operation, null);
        }
        return result == null ? Geometry.Empty : Geometry.Combine(result, new RectangleGeometry(bounds), GeometryCombineMode.Intersect, null);
    }

    public static (int Width, int Height) OutputSize(CropItem crop, CropLayoutPart[]? parts = null)
    {
        parts ??= crop.LayoutParts;
        if (parts.Length == 0) return (Math.Max(1, crop.Width), Math.Max(1, crop.Height));
        var valid = parts.Where(p => IsValidPart(p, crop)).ToArray();
        return valid.Length == 0 ? (1, 1)
            : (Math.Max(1, valid.Max(p => p.OutputX + p.OutputWidth)), Math.Max(1, valid.Max(p => p.OutputY + p.OutputHeight)));
    }

    private static Matrix SliceMatrix(CropLayoutPart p)
    {
        var m = Matrix.Identity;
        m.Translate(-p.X, -p.Y);
        m.Rotate(p.Rotation);
        if (p.Rotation == 90) m.Translate(p.Height, 0);
        else if (p.Rotation == 180) m.Translate(p.Width, p.Height);
        else if (p.Rotation == 270) m.Translate(0, p.Width);
        var swapped = p.Rotation == 90 || p.Rotation == 270;
        m.Scale(p.OutputWidth / (double)(swapped ? p.Height : p.Width), p.OutputHeight / (double)(swapped ? p.Width : p.Height));
        m.Translate(p.OutputX, p.OutputY);
        return m;
    }

    private static Geometry SliceMask(Geometry sourceMask, CropLayoutPart p) =>
        Geometry.Combine(sourceMask, new RectangleGeometry(new Rect(p.X, p.Y, p.Width, p.Height)), GeometryCombineMode.Intersect, null);

    private sealed record Slice(Geometry Mask, MatrixTransform Transform);
    private sealed class RenderPlan
    {
        public int Width, Height;
        public CropShape Shape;
        public CropMaskPart[] MaskParts = Array.Empty<CropMaskPart>();
        public CropLayoutPart[] Parts = Array.Empty<CropLayoutPart>();
        public Geometry SourceMask = Geometry.Empty;
        public Geometry OutputMask = Geometry.Empty;
        public Slice[] Slices = Array.Empty<Slice>();
        public (int Width, int Height) Size;
        public double LastWidth = -1, LastHeight = -1;
        public Geometry? LastDisplay;
    }
    private static readonly ConditionalWeakTable<CropItem, RenderPlan> Plans = new();

    private static RenderPlan GetPlan(CropItem crop, CropLayoutPart[] parts)
    {
        // Preview arrays are independently edited. Cache only committed immutable snapshots.
        var committed = ReferenceEquals(parts, crop.LayoutParts);
        var plan = committed ? Plans.GetValue(crop, _ => new RenderPlan()) : new RenderPlan();
        if (plan.Width == crop.Width && plan.Height == crop.Height && plan.Shape == crop.Shape &&
            ReferenceEquals(plan.MaskParts, crop.MaskParts) && ReferenceEquals(plan.Parts, parts) &&
            plan.Size.Width > 0) return plan;
        plan.Width = crop.Width; plan.Height = crop.Height; plan.Shape = crop.Shape;
        plan.MaskParts = crop.MaskParts; plan.Parts = parts; plan.Size = OutputSize(crop, parts);
        plan.SourceMask = Mask(crop.MaskParts, crop.Shape, new Rect(0,0,Math.Max(1,crop.Width),Math.Max(1,crop.Height)));
        if (plan.SourceMask.CanFreeze) plan.SourceMask.Freeze();
        var slices = new List<Slice>();
        Geometry output = parts.Length == 0 ? plan.SourceMask : Geometry.Empty;
        foreach (var part in parts)
        {
            if (!IsValidPart(part, crop)) continue;
            var clip = SliceMask(plan.SourceMask, part);
            if (clip.CanFreeze) clip.Freeze();
            var transform = new MatrixTransform(SliceMatrix(part));
            transform.Freeze();
            slices.Add(new Slice(clip, transform));
            var moved = clip.Clone();
            moved.Transform = transform;
            output = Geometry.Combine(output, moved, GeometryCombineMode.Union, null);
        }
        if (output.CanFreeze) output.Freeze();
        plan.OutputMask = output; plan.Slices = slices.ToArray(); plan.LastDisplay = null;
        return plan;
    }

    public static Geometry DisplayMask(CropItem crop, double width, double height)
    {
        var plan = GetPlan(crop, crop.LayoutParts);
        if (plan.LastDisplay != null && plan.LastWidth == width && plan.LastHeight == height)
            return plan.LastDisplay;
        var scaled = plan.OutputMask.Clone();
        scaled.Transform = new ScaleTransform(width / plan.Size.Width, height / plan.Size.Height);
        if (scaled.CanFreeze) scaled.Freeze();
        plan.LastDisplay = scaled; plan.LastWidth = width; plan.LastHeight = height;
        return scaled;
    }

    public static bool IsValidPart(CropLayoutPart p, CropItem crop) =>
        p.X >= 0 && p.Y >= 0 && p.Width > 0 && p.Height > 0 &&
        (long)p.X + p.Width <= crop.Width && (long)p.Y + p.Height <= crop.Height &&
        p.OutputX >= 0 && p.OutputY >= 0 && p.OutputWidth > 0 && p.OutputHeight > 0 &&
        (long)p.OutputX + p.OutputWidth <= 16384 && (long)p.OutputY + p.OutputHeight <= 16384 &&
        p.Rotation is 0 or 90 or 180 or 270;

    public static ImageSource Render(CropItem crop, BitmapSource source, CropLayoutPart[]? parts = null)
    {
        parts ??= crop.LayoutParts;
        var plan = GetPlan(crop, parts);
        var size = plan.Size;
        var sourceRect = new Rect(0, 0, Math.Max(1, crop.Width), Math.Max(1, crop.Height));
        var root = new DrawingGroup();
        root.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, size.Width, size.Height))));
        if (parts.Length == 0)
        {
            var group = new DrawingGroup { ClipGeometry = plan.SourceMask };
            group.Children.Add(new ImageDrawing(source, sourceRect));
            root.Children.Add(group);
        }
        else
        {
            foreach (var slice in plan.Slices)
            {
                var group = new DrawingGroup { ClipGeometry = slice.Mask, Transform = slice.Transform };
                group.Children.Add(new ImageDrawing(source, sourceRect));
                root.Children.Add(group);
            }
        }
        var image = new DrawingImage(root);
        if (image.CanFreeze) image.Freeze();
        return image;
    }
}
