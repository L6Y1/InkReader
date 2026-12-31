using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace InkReader.App.Views;

/// <summary>
/// 书架视图 · 所有 Popup 的定位、右键对齐与贴边翻转计算。
/// </summary>
public partial class ShelfView
{
    private static double Clamp(double value, double min, double max)
        => max < min ? min : Math.Clamp(value, min, max);

    private CustomPopupPlacement[] SortPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        var work = SystemParameters.WorkArea;
        double x = Clamp(targetPoint.X + targetSize.Width - popupSize.Width,
            12, work.Right - popupSize.Width - 12);
        double y = targetPoint.Y + targetSize.Height + 6;
        if (y + popupSize.Height > work.Bottom - 12)
            y = targetPoint.Y - popupSize.Height - 6;
        y = Clamp(y, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    private static RightClickPlacement CaptureRightClickPlacement(FrameworkElement target, Point clickInTarget)
    {
        var dpi = VisualTreeHelper.GetDpi(target);
        return new RightClickPlacement(
            target.PointToScreen(clickInTarget),
            target.PointToScreen(new Point(0, 0)),
            dpi.DpiScaleX, dpi.DpiScaleY);
    }

    private static CustomPopupPlacement[]? PlaceMenuAtClick(
        Size popupSize, RightClickPlacement? placement, PopupPrimaryAxis axis)
    {
        if (placement is not { } p) return null;
        var work = SystemParameters.WorkArea;
        double right = work.Right * p.DpiScaleX;
        double bottom = work.Bottom * p.DpiScaleY;
        double marginX = 12 * p.DpiScaleX;
        double marginY = 12 * p.DpiScaleY;
        double x = p.MouseScreen.X;
        double y = p.MouseScreen.Y;
        if (x + popupSize.Width > right - marginX)
            x = p.MouseScreen.X - popupSize.Width;
        if (y + popupSize.Height > bottom - marginY)
            y = p.MouseScreen.Y - popupSize.Height;
        x = Clamp(x, marginX, right - popupSize.Width - marginX);
        y = Clamp(y, marginY, bottom - popupSize.Height - marginY);
        return [new CustomPopupPlacement(
            new Point(x - p.TargetScreen.X, y - p.TargetScreen.Y), axis)];
    }

    private CustomPopupPlacement[] ShelfMenuPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        if (PlaceMenuAtClick(popupSize, _shelfMenuPlacement, PopupPrimaryAxis.Vertical) is { } atClick)
            return atClick;

        var work = SystemParameters.WorkArea;
        double x = Clamp(targetPoint.X, 12, work.Right - popupSize.Width - 12);
        double y = targetPoint.Y + targetSize.Height + 6;
        if (y + popupSize.Height > work.Bottom - 12)
            y = targetPoint.Y - popupSize.Height - 6;
        y = Clamp(y, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Vertical)];
    }

    private CustomPopupPlacement[] BookMenuPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        if (PlaceMenuAtClick(popupSize, _bookMenuPlacement, PopupPrimaryAxis.Horizontal) is { } atClick)
            return atClick;

        var work = SystemParameters.WorkArea;
        double x = targetPoint.X + 8;
        if (x + popupSize.Width > work.Right - 12)
            x = targetPoint.X + targetSize.Width - popupSize.Width - 8;
        x = Clamp(x, 12, work.Right - popupSize.Width - 12);
        double y = Clamp(targetPoint.Y + 8, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    private CustomPopupPlacement[] MoreShelvesPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        var target = MoreShelvesPopup.PlacementTarget as FrameworkElement
                     ?? (FrameworkElement?)_moreShelvesButton ?? this;
        var dpi = VisualTreeHelper.GetDpi(target);
        double gap = 6 * dpi.DpiScaleY;
        double x = targetPoint.X + targetSize.Width - popupSize.Width;
        double y = targetPoint.Y + targetSize.Height + gap;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    private CustomPopupPlacement[] CopyTargetPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        var target = CopyTargetPopup.PlacementTarget as FrameworkElement ?? BookBatchCopy;
        var dpi = VisualTreeHelper.GetDpi(target);
        double gap = 6 * dpi.DpiScaleY;
        var screenTopLeft = target.PointToScreen(new Point(0, 0));
        double x = targetSize.Width - popupSize.Width;
        double minX = 12 * dpi.DpiScaleX - screenTopLeft.X;
        if (x < minX) x = minX;
        double y = targetSize.Height + gap;
        double workBottom = SystemParameters.WorkArea.Bottom * dpi.DpiScaleY - 12 * dpi.DpiScaleY;
        if (screenTopLeft.Y + y + popupSize.Height > workBottom)
            y = -popupSize.Height - gap;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Vertical)];
    }

    private CustomPopupPlacement[] BookSubmenuPopup_PlacementCallback(Size popupSize, Size targetSize, Point targetPoint)
    {
        var work = SystemParameters.WorkArea;
        double x = targetPoint.X + targetSize.Width + 2;
        if (x + popupSize.Width > work.Right - 12)
            x = targetPoint.X - popupSize.Width - 2;
        x = Clamp(x, 12, work.Right - popupSize.Width - 12);
        double y = Clamp(targetPoint.Y - 4, 12, work.Bottom - popupSize.Height - 12);
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }
}
