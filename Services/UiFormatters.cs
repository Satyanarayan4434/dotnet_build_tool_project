namespace BeanLedger.Services;

public static class UiFormatters
{
    public static string StatusLabel(string status) => status switch
    {
        "out" => "Out of Stock",
        "low" => "Low Stock",
        _ => "In Stock"
    };

    public static string FormatQty(decimal value, string unit) => $"{value:0.###} {unit}";

    public static string FormatSignedQty(decimal delta, string unit) =>
        delta > 0m ? $"+{delta:0.###} {unit}" : $"{delta:0.###} {unit}";

    public static string FormatMoney(decimal value) => $"${value:N2}";
}
