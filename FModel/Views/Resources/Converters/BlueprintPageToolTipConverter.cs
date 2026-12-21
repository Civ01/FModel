using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using FModel.Viewers.BlueprintGraph;

namespace FModel.Views.Resources.Converters;

/// <summary>[BlueprintPage, bool verboseFlags] → the Graph dropdown entry's hover text (null for the Event Graph).</summary>
public class BlueprintPageToolTipConverter : IMultiValueConverter
{
    public static readonly BlueprintPageToolTipConverter Instance = new();

    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var page = values.Length > 0 ? values[0] as BlueprintPage : null;
        var verbose = values.Length > 1 && values[1] is true;
        return BlueprintGraphTooltips.ForPage(page, verbose);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
