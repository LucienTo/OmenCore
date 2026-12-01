using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OmenCore.Lite.Views
{
    /// <summary>
    /// Picks how a tile's icon (its Tag) is drawn: a Geometry from Icons.cs as a stroked Path,
    /// anything else as a Segoe Fluent glyph. Uses keyed templates on purpose: an implicit
    /// DataTemplate for String also captured the tile's tooltip text and drew it in the icon font
    /// (empty boxes).
    /// </summary>
    public sealed class GlyphTemplateSelector : DataTemplateSelector
    {
        public DataTemplate? GlyphTemplate { get; set; }
        public DataTemplate? GeometryTemplate { get; set; }
        public DataTemplate? FilledTemplate { get; set; }

        public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item switch
        {
            FilledIcon => FilledTemplate,
            Geometry => GeometryTemplate,
            _ => GlyphTemplate,
        };
    }
}
