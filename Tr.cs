using System.Windows.Markup;
using CentrePC.Core;

namespace CentrePC;

/// <summary>Texte traduit dans le XAML : Text="{local:Tr Welcome.Intro.Title}" (clé de Langues\fr.json).</summary>
[MarkupExtensionReturnType(typeof(string))]
public class Tr : MarkupExtension
{
    public Tr() { }
    public Tr(string key) { Key = key; }

    [ConstructorArgument("key")]
    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
