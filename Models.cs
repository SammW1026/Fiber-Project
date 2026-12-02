using System.ComponentModel;
using System.Text.Json.Serialization;

namespace FiberBlueprint;

// Model classes for JSON input.
// The [Category]/[Description] attributes are only used by the editor window's
// property grid; they do not change the JSON format.

public class Network
{
    [Category("Project"), Description("Project name shown in the title block banner.")]
    public string Name { get; set; } = "";

    [Category("Project"), Description("Revision letter shown in the title block.")]
    public string Revision { get; set; } = "A";

    [Category("Project"), Description("Name shown in the DRAWN BY box of the title block.")]
    public string DrawnBy { get; set; } = "";

    [Browsable(false)]
    public List<Pedestal> Pedestals { get; set; } = new();
}

public class Pedestal
{
    [Category("Pedestal"), Description("Pedestal (cabinet / handhole) name.")]
    public string Name { get; set; } = "";

    [Browsable(false)]
    public List<Splitter> Splitters { get; set; } = new();
}

public class Splitter
{
    [Category("Splitter"), Description("Splitter name, e.g. PON1_1. Must be unique in the network.")]
    public string Name { get; set; } = "";

    [Category("Splitter"), Description("Split ratio 1:N (2, 4, 8, 16 or 32 output ports).")]
    [TypeConverter(typeof(RatioConverter))]
    public int Ratio { get; set; }

    [Category("Splitter"), Description("Feed source, e.g. OLT port 1. Only used when no cable feeds this splitter.")]
    public string Input { get; set; } = "";

    [Browsable(false)]
    public List<Cable> Cables { get; set; } = new();
}

public class Cable
{
    [Category("Cable"), Description("Output port on the splitter (1 to the splitter ratio).")]
    public int Port { get; set; }

    [Category("Cable"), Description("Cable label, e.g. CBL#2-01.")]
    public string Label { get; set; } = "";

    [Category("Cable"), Description("Where the cable goes (house, building...). Optional when it feeds a splitter.")]
    public string Endpoint { get; set; } = "";

    [Category("Cable"), Description("Connector type at the far end.")]
    public string Connector { get; set; } = "SC-APC";

    [Category("Cable"), Description("Name of a downstream splitter this cable feeds. Leave blank for a drop cable.")]
    [TypeConverter(typeof(SplitterNameConverter))]
    public string? Feeds { get; set; }

    [Category("Details"), DisplayName("Length (ft)"), Description("Cable length in feet. Optional; shown in the cable schedule totals.")]
    public double? LengthFt { get; set; }

    [Category("Details"), Description("Free text notes, e.g. 'bored under road'. Optional; shown in the cable schedule.")]
    public string? Notes { get; set; }
}

// Drop-down of the allowed ratios in the editor's property grid.
public class RatioConverter : Int32Converter
{
    public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => true;
    public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => true;
    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context) =>
        new(Validator.AllowedRatios);
}

// Drop-down of splitter names for Cable.Feeds. The editor sets Current to the open network.
public class SplitterNameConverter : StringConverter
{
    [JsonIgnore] public static Network? Current { get; set; }

    public override bool GetStandardValuesSupported(ITypeDescriptorContext? context) => true;
    public override bool GetStandardValuesExclusive(ITypeDescriptorContext? context) => false; // can still type a name
    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext? context)
    {
        var names = new List<string> { "" };
        if (Current != null)
            names.AddRange(Current.Pedestals.SelectMany(p => p.Splitters).Select(s => s.Name)
                .Where(n => !string.IsNullOrWhiteSpace(n)));
        return new StandardValuesCollection(names);
    }
}
