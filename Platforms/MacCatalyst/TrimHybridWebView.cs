using Mono.Cecil;
using Mono.Linker.Steps;

// The Apple registrar roots NSObject callbacks even when MAUI disables HybridWebView.
// Remove only these synthetic roots. ILLink still follows any real references.
public sealed class TrimHybridWebView : BaseStep
{
    protected override void ProcessAssembly(AssemblyDefinition assembly)
    {
        if (assembly.Name.Name != "Microsoft.Maui")
            return;

        var module = assembly.MainModule;
        for (int i = module.Resources.Count - 1; i >= 0; i--)
        {
            if (module.Resources[i].Name == "_framework/hybridwebview.js")
                module.Resources.RemoveAt(i);
        }

        foreach (var method in module.GetType("<Module>").Methods)
        {
            if (!method.IsStatic || !method.IsConstructor)
                continue;

            var attributes = method.CustomAttributes;
            for (int i = attributes.Count - 1; i >= 0; i--)
            {
                var attribute = attributes[i];
                if (attribute.AttributeType.FullName == "System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute"
                    && attribute.ConstructorArguments.Count == 2
                    && attribute.ConstructorArguments[1].Value is TypeReference type
                    && type.FullName is "Microsoft.Maui.Platform.MauiHybridWebView"
                        or "Microsoft.Maui.Handlers.HybridWebViewHandler/SchemeHandler"
                        or "Microsoft.Maui.Handlers.HybridWebViewHandler/WebViewScriptMessageHandler")
                    attributes.RemoveAt(i);
            }
        }
    }
}
