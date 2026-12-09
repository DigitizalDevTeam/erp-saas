using ErpPos.Desktop.Localization;

namespace ErpPos.Desktop.Pages;

/// <summary>A choice in a combo box: an id (warehouses, users), or a number, with a text key or plain text.</summary>
public sealed record OptionItem(Guid? Id, string Text, int Value = 0)
{
    public static OptionItem None() => new(null, "Common_None");

    /// <summary>Translated when <see cref="Text"/> is a text key.</summary>
    public string Label
    {
        get
        {
            var t = LocalizationManager.Instance[Text];
            return t.StartsWith('[') ? Text : t;
        }
    }

    public override string ToString() => Label;
}
