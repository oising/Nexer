using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Globalization;

namespace Nexer.Preview.Projection;

public sealed record PreviewDiagnostic(string Severity, string Message, int Line, int Column);

public sealed record ProjectionResult(
    string? Xaml,
    IReadOnlyList<PreviewDiagnostic> Diagnostics,
    IReadOnlyDictionary<int, (int Line, int Column)> SourceLineMap)
{
    /// <summary>
    /// Maps a line and column reported for projected XAML back to the source element that produced that line.
    /// Projected attributes share their element's line, so the mapped column is the element's source column.
    /// Lines without a direct entry use the nearest preceding mapped element line.
    /// </summary>
    public (int Line, int Column) MapSourceLocation(int line, int column)
    {
        if (SourceLineMap.TryGetValue(line, out var exact))
            return exact;

        for (var candidate = line; candidate > 0; candidate--)
        {
            if (SourceLineMap.TryGetValue(candidate, out var preceding))
                return preceding;
        }

        return (1, 1);
    }
}

public static class PreviewProjector
{
    private const string UiNamespace = "https://nexer.dev/ui";
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const int MaximumSourceLength = 1_048_576;
    private const int MaximumElementCount = 5_000;
    private const int MaximumDepth = 64;
    private const int MaximumAttributesPerElement = 256;
    private const int MaximumAttributeCount = 20_000;
    private const int MaximumLayoutSize = 500;
    private const int MaximumCoordinate = 1_000;
    private const int MaximumPropertyTextLength = 4_096;

    private static readonly XNamespace Ui = UiNamespace;
    private static readonly XNamespace Xaml = XamlNamespace;

    private static readonly IReadOnlyDictionary<string, HashSet<string>> SafeAttributes =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["Window"] = Set("Title", "Bounds", "X", "Y", "Width", "Height", "Centered", "Resizable",
                "Modal", "CloseBox", "ZoomBox", "HideOnClose", "AbsolutePosition", "MinimumWidth",
                "MinimumHeight", "MaximumWidth", "MaximumHeight", "Visible", "Enabled"),
            ["ScrollableWindow"] = Set("Title", "Bounds", "X", "Y", "Width", "Height", "Centered", "Resizable",
                "Modal", "CloseBox", "ZoomBox", "HideOnClose", "AbsolutePosition", "MinimumWidth",
                "MinimumHeight", "MaximumWidth", "MaximumHeight", "Visible", "Enabled",
                "HasVerticalScroller", "HasHorizontalScroller", "VerticalValue", "HorizontalValue"),
            ["Desktop"] = Set("Title", "Bounds", "X", "Y", "Width", "Height", "Centered", "Resizable",
                "Modal", "CloseBox", "ZoomBox", "HideOnClose", "AbsolutePosition", "MinimumWidth",
                "MinimumHeight", "MaximumWidth", "MaximumHeight", "Visible", "Enabled"),
            ["Application"] = Set("ConfirmExit", "HideMenuBar", "HideStatusBar", "SmartPlacement"),
            ["Label"] = Set("Text", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["Button"] = Set("Text", "X", "Y", "Width", "Height", "Visible", "Enabled", "ShowShadow"),
            ["CheckBox"] = Set("Text", "Checked", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["RadioGroup"] = Set("Text", "Selected", "RequiresSelection", "X", "Y", "Width", "Height",
                "Visible", "Enabled"),
            ["RadioButton"] = Set("Text", "IsSelected", "Visible", "Enabled"),
            ["Field"] = Set("Text", "Fixed", "InsertMode", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["PasswordField"] = Set("Text", "Fixed", "InsertMode", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["Spinner"] = Set("X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["ProgressBar"] = Set("Minimum", "Maximum", "Value", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["Text"] = Set("Content", "Justification", "LineSpacing", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["Panel"] = Set("Title", "TitlePosition", "BorderStyle", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["SplitPane"] = Set("Vertical", "Split", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["ComboBox"] = Set("Text", "SelectedIndex", "LimitToListValue", "MaxValuesHeight", "X", "Y", "Width",
                "Height", "Visible", "Enabled"),
            ["List"] = Set("SelectedIndex", "X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["TreeView"] = Set("X", "Y", "Width", "Height", "Visible", "Enabled"),
            ["TreeItem"] = Set("Text", "IsExpanded", "IsExpandable", "IsSelectable"),
            ["Menu"] = Set("Title"),
            ["MenuItem"] = Set("Text", "Checkable", "Checked"),
            ["SubMenu"] = Set("Text"),
            ["MenuSeparator"] = Set(),
            ["StatusBar"] = Set("Text"),
            ["StatusKey"] = Set("Key", "Text"),
            ["AnchorLayout"] = Set(),
            ["BoxLayout"] = Set("Orientation"),
            ["StretchLayout"] = Set(),
            ["Window.Layout"] = Set(),
            ["Window.StatusBar"] = Set(),
            ["Application.Menus"] = Set(),
            ["Application.Desktop"] = Set(),
            ["Desktop.Layout"] = Set(),
            ["Desktop.StatusBar"] = Set(),
            ["ScrollableWindow.Layout"] = Set(),
            ["ScrollableWindow.StatusBar"] = Set()
        };

    private static readonly IReadOnlyDictionary<string, HashSet<string>> AllowedChildren =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["Window"] = Set("Label", "Button", "CheckBox", "RadioGroup", "Field", "PasswordField",
                "Spinner", "ProgressBar", "Text", "Panel", "SplitPane", "ComboBox", "List", "TreeView",
                "Window.Layout", "Window.StatusBar"),
            ["ScrollableWindow"] = Set("Label", "Button", "CheckBox", "RadioGroup", "Field", "PasswordField",
                "Spinner", "ProgressBar", "Text", "Panel", "SplitPane", "ComboBox", "List", "TreeView",
                "Window.Layout", "Window.StatusBar", "ScrollableWindow.Layout", "ScrollableWindow.StatusBar"),
            ["Application"] = Set("Application.Menus", "Application.Desktop"),
            ["Application.Desktop"] = Set("Desktop"),
            ["Window.Layout"] = Set("AnchorLayout", "BoxLayout", "StretchLayout"),
            ["Window.StatusBar"] = Set("StatusBar"),
            ["ScrollableWindow.Layout"] = Set("AnchorLayout", "BoxLayout", "StretchLayout"),
            ["ScrollableWindow.StatusBar"] = Set("StatusBar"),
            ["Desktop.Layout"] = Set("AnchorLayout", "BoxLayout", "StretchLayout"),
            ["Desktop.StatusBar"] = Set("StatusBar"),
            ["StatusBar"] = Set("StatusKey"),
            ["Desktop"] = Set("Label", "Button", "CheckBox", "RadioGroup", "Field", "PasswordField",
                "Spinner", "ProgressBar", "Text", "Panel", "SplitPane", "ComboBox", "List", "TreeView",
                "Desktop.Layout", "Desktop.StatusBar"),
            ["Application.Menus"] = Set("Menu"),
            ["Menu"] = Set("MenuItem", "MenuSeparator", "SubMenu"),
            ["SubMenu"] = Set("MenuItem", "MenuSeparator", "SubMenu"),
            ["Panel"] = Set("Label", "Button", "CheckBox", "RadioGroup", "Field", "PasswordField",
                "Spinner", "ProgressBar", "Text", "Panel", "SplitPane", "ComboBox", "List", "TreeView"),
            ["SplitPane"] = Set("Label", "Button", "CheckBox", "RadioGroup", "Field", "PasswordField",
                "Spinner", "ProgressBar", "Text", "Panel", "SplitPane", "ComboBox", "List", "TreeView"),
            ["RadioGroup"] = Set("RadioButton"),
            ["ComboBox"] = Set("x:String"),
            ["List"] = Set("x:String"),
            ["TreeView"] = Set("TreeItem"),
            ["TreeItem"] = Set("TreeItem")
        };

    private static readonly HashSet<string> EventAttributes = Set(
        "Click", "Changed", "Submitted", "LostFocus", "SelectionChanged", "ItemActivated", "ItemClicked",
        "SpinUp", "SpinDown", "ValueChanged", "Closing", "Closed", "Activated", "Deactivated",
        "AttachedToTree", "DetachedFromTree", "Exited", "StartFailed", "TextSelected", "ClipboardWrite");

    public static ProjectionResult Project(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var diagnostics = new List<PreviewDiagnostic>();
        if (source.Length > MaximumSourceLength)
        {
            diagnostics.Add(new PreviewDiagnostic("error", "XAML exceeds the preview size limit.", 1, 1));
            return new ProjectionResult(null, diagnostics, new Dictionary<int, (int, int)>());
        }

        XDocument document;
        try
        {
            ValidateXmlLimits(source);
            using var textReader = new StringReader(source);
            using var reader = XmlReader.Create(textReader, CreateReaderSettings());
            document = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException exception)
        {
            diagnostics.Add(new PreviewDiagnostic(
                "error",
                $"Invalid or unsupported XML: {LimitDiagnosticText(exception.Message)}",
                Math.Max(1, exception.LineNumber),
                Math.Max(1, exception.LinePosition)));
            return new ProjectionResult(null, diagnostics, new Dictionary<int, (int, int)>());
        }

        var root = document.Root;
        if (root is null || root.Name.Namespace != Ui ||
            root.Name.LocalName is not ("Window" or "ScrollableWindow" or "Application"))
        {
            AddDiagnostic(diagnostics, "error", "The preview root must be a Nexer Window or Application.", root);
            return new ProjectionResult(null, diagnostics, new Dictionary<int, (int, int)>());
        }

        var state = new ProjectionState(diagnostics);
        CollectResources(root, state);
        var projectedRoot = ProjectElement(root, null, state, 1);
        if (projectedRoot is null)
            return new ProjectionResult(null, diagnostics, state.SourceLineMap);

        var output = new StringBuilder();
        WriteElement(projectedRoot, output, state, 0, true);
        if (output.Length >= MaximumSourceLength)
        {
            AddDiagnostic(diagnostics, "error", "Projected XAML exceeds the preview size limit.", root);
            return new ProjectionResult(null, diagnostics, state.SourceLineMap);
        }
        output.Append('\n');
        return new ProjectionResult(output.ToString(), diagnostics, state.SourceLineMap);
    }

    private static XElement? ProjectElement(XElement source, string? parentName, ProjectionState state, int depth)
    {
        if (++state.ElementCount > MaximumElementCount || depth > MaximumDepth)
        {
            AddDiagnostic(state.Diagnostics, "warning", "Element limit reached; remaining content was omitted.", source);
            return null;
        }

        var sourceName = SourceName(source);
        var isUiElement = source.Name.Namespace == Ui && SafeAttributes.ContainsKey(sourceName);
        var isString = source.Name == Xaml + "String" && parentName is "ComboBox" or "List";
        var allowedByParent = parentName is null
            ? sourceName is "Window" or "ScrollableWindow" or "Application"
            : AllowedChildren.TryGetValue(parentName, out var allowed) && allowed.Contains(sourceName);

        if (!isUiElement && !isString || !allowedByParent)
        {
            AddDiagnostic(state.Diagnostics, "warning",
                $"Unsupported XAML element '{LimitDiagnosticText(source.Name.ToString())}'; it was omitted.", source);
            if (parentName is "Window" or "ScrollableWindow" or "Desktop" or "Panel")
                return CreatePlaceholder(source, state);
            return null;
        }

        var result = isString ? new XElement(Xaml + "String") : new XElement(source.Name.LocalName);
        state.SourceLocations[result] = GetLocation(source);

        if (isString)
        {
            if (source.HasAttributes)
                AddDiagnostic(state.Diagnostics, "warning", "Attributes on x:String are not projected.", source);
            if (source.HasElements)
                AddDiagnostic(state.Diagnostics, "warning", "Nested markup in x:String was omitted.", source);
            var text = string.Concat(source.Nodes().OfType<XText>().Select(node => node.Value))
                .Replace('\r', ' ').Replace('\n', ' ');
            if (source.HasElements)
                return result;
            if (text.Length > MaximumPropertyTextLength)
                AddDiagnostic(state.Diagnostics, "warning", "x:String exceeds the preview text limit and was omitted.", source);
            else if (text.Contains('{') || text.Contains('}'))
                AddDiagnostic(state.Diagnostics, "warning", "Markup-like text in x:String was omitted.", source);
            else
                result.Value = text;
            return result;
        }

        foreach (var attribute in source.Attributes())
        {
            if (attribute.IsNamespaceDeclaration)
            {
                var uri = attribute.Value;
                if (uri != UiNamespace && uri != XamlNamespace)
                    AddDiagnostic(state.Diagnostics, "warning",
                        $"Namespace '{LimitDiagnosticText(uri)}' is not allowed in preview XAML.", attribute);
                continue;
            }

            if (attribute.Name.Namespace == Xaml && attribute.Name.LocalName == "Name")
            {
                if (IsSafeName(attribute.Value) && state.Names.Add(attribute.Value))
                    result.SetAttributeValue(Xaml + "Name", attribute.Value);
                else
                    AddDiagnostic(state.Diagnostics, "warning", "Invalid or duplicate x:Name was removed.", attribute);
                continue;
            }

            if (attribute.Name.Namespace == Xaml &&
                attribute.Name.LocalName is "Class" or "DataType")
            {
                AddDiagnostic(state.Diagnostics, "warning", $"x:{attribute.Name.LocalName} is not used in preview and was removed.", attribute);
                continue;
            }

            if (attribute.Name.Namespace == Xaml)
            {
                AddDiagnostic(state.Diagnostics, "warning", $"Unsupported XAML directive '{attribute.Name}'; it was removed.", attribute);
                continue;
            }

            if (attribute.Name.Namespace == XNamespace.None && attribute.Name.LocalName == "AnchorLayout.Anchor")
            {
                var anchorValue = attribute.Value;
                var anchorWarning = "";
                var resolved = HasAnchorableTarget(sourceName) &&
                               TryResolveAttributeValue(source, attribute.Value, state, out anchorValue, out anchorWarning);
                if (resolved && TryNormalizePropertyValue(sourceName, "AnchorLayout.Anchor", anchorValue, out var anchor))
                    result.SetAttributeValue("AnchorLayout.Anchor", anchor);
                else
                    AddDiagnostic(state.Diagnostics, "warning",
                        anchorWarning.Length > 0 ? anchorWarning : "Invalid AnchorLayout.Anchor value was removed.",
                        attribute);
                continue;
            }

            if (attribute.Name.Namespace != XNamespace.None)
            {
                AddDiagnostic(state.Diagnostics, "warning",
                    $"Namespaced attribute '{LimitDiagnosticText(attribute.Name.ToString())}' is not allowed.", attribute);
                continue;
            }

            if (EventAttributes.Contains(attribute.Name.LocalName))
            {
                AddDiagnostic(state.Diagnostics, "warning",
                    $"Event handler '{LimitDiagnosticText(attribute.Name.LocalName)}' was removed.", attribute);
                continue;
            }

            if (!SafeAttributes[sourceName].Contains(attribute.Name.LocalName))
            {
                AddDiagnostic(state.Diagnostics, "warning",
                    $"Property '{LimitDiagnosticText(attribute.Name.LocalName)}' is not on the preview allowlist.", attribute);
                continue;
            }

            if (!TryResolveAttributeValue(source, attribute.Value, state, out var propertyValue, out var valueWarning))
            {
                AddDiagnostic(state.Diagnostics, "warning", valueWarning, attribute);
                continue;
            }

            if (!TryNormalizePropertyValue(sourceName, attribute.Name.LocalName, propertyValue, out var normalizedValue))
            {
                AddDiagnostic(state.Diagnostics, "warning", $"Invalid or out-of-range value for '{attribute.Name.LocalName}' was removed.", attribute);
                continue;
            }

            result.SetAttributeValue(attribute.Name.LocalName, normalizedValue);
        }

        foreach (var child in source.Elements())
        {
            if (IsResourcePropertyElement(child, sourceName))
                continue;

            var projectedChild = ProjectElement(child, sourceName, state, depth + 1);
            if (projectedChild is not null)
                result.Add(projectedChild);
        }

        foreach (var text in source.Nodes().OfType<XText>())
        {
            if (string.IsNullOrWhiteSpace(text.Value))
                continue;
            AddDiagnostic(state.Diagnostics, "warning", "Unexpected text content was omitted.", text);
        }

        return result;
    }

    private static XElement CreatePlaceholder(XElement source, ProjectionState state)
    {
        var placeholder = new XElement("Label",
            new XAttribute("Text", $"[Preview omitted: {LimitDiagnosticText(source.Name.LocalName)}]"));
        foreach (var attributeName in new[] { "X", "Y", "Width", "Height" })
        {
            var attribute = source.Attribute(attributeName);
            if (attribute is null)
                continue;

            if (TryResolveAttributeValue(source, attribute.Value, state, out var propertyValue, out var warning) &&
                TryNormalizePropertyValue("Label", attributeName, propertyValue, out var value))
            {
                placeholder.SetAttributeValue(attributeName, value);
            }
            else
            {
                AddDiagnostic(state.Diagnostics, "warning",
                    warning.Length > 0
                        ? warning
                        : $"Invalid or out-of-range placeholder layout property '{attributeName}' was omitted.",
                    attribute);
            }
        }
        state.SourceLocations[placeholder] = GetLocation(source);
        return placeholder;
    }

    private static void WriteElement(XElement element, StringBuilder output, ProjectionState state, int depth, bool root = false)
    {
        if (output.Length >= MaximumSourceLength)
            return;

        if (output.Length > 0 && output[^1] != '\n')
        {
            output.Append('\n');
            state.OutputLine++;
        }
        output.Append(' ', depth * 2);

        var outputLine = state.OutputLine;
        var location = state.SourceLocations.TryGetValue(element, out var sourceLocation)
            ? sourceLocation
            : (1, 1);
        state.SourceLineMap[outputLine] = location;

        var isString = element.Name == Xaml + "String";
        var tag = isString ? "x:String" : element.Name.LocalName;
        output.Append('<').Append(tag);
        if (root)
            output.Append(" xmlns=\"").Append(UiNamespace).Append("\" xmlns:x=\"").Append(XamlNamespace).Append('"');

        IEnumerable<XAttribute> attributes = element.Attributes();
        if (element.Name.LocalName == "ScrollableWindow")
        {
            attributes = attributes.OrderBy(attribute => attribute.Name.LocalName switch
            {
                "HasVerticalScroller" or "HasHorizontalScroller" => 0,
                "VerticalValue" or "HorizontalValue" => 1,
                _ => 2
            });
        }

        foreach (var attribute in attributes)
        {
            var attributeName = attribute.Name.Namespace == Xaml ? $"x:{attribute.Name.LocalName}" : attribute.Name.LocalName;
            output.Append(' ').Append(attributeName).Append("=\"").Append(EscapeAttribute(attribute.Value)).Append('"');
        }

        if (!element.HasElements && !element.Nodes().OfType<XText>().Any())
        {
            output.Append(" />");
            return;
        }

        output.Append('>');
        if (isString || !element.HasElements && element.Nodes().OfType<XText>().Any())
        {
            foreach (var text in element.Nodes().OfType<XText>())
                output.Append(EscapeText(text.Value));
            output.Append("</").Append(tag).Append('>');
            return;
        }

        foreach (var child in element.Elements())
            WriteElement(child, output, state, depth + 1);
        output.Append('\n').Append(' ', depth * 2).Append("</").Append(tag).Append('>');
        state.OutputLine++;
        state.SourceLineMap[state.OutputLine] = location;
    }

    private static string SourceName(XElement element) =>
        element.Name.Namespace == Xaml ? $"x:{element.Name.LocalName}" : element.Name.LocalName;

    private static bool IsLiteral(string value) => !value.Contains('{') && !value.Contains('}');

    private static XmlReaderSettings CreateReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        MaxCharactersInDocument = MaximumSourceLength,
        MaxCharactersFromEntities = 0
    };

    private static void ValidateXmlLimits(string source)
    {
        using var textReader = new StringReader(source);
        using var reader = XmlReader.Create(textReader, CreateReaderSettings());
        var elementCount = 0;
        var attributeCount = 0;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
                continue;

            var info = (IXmlLineInfo)reader;
            if (reader.Depth >= MaximumDepth)
                throw new XmlException("XML nesting exceeds the preview depth limit.", null,
                    info.LineNumber, info.LinePosition);
            if (++elementCount > MaximumElementCount)
                throw new XmlException("XML element count exceeds the preview limit.", null,
                    info.LineNumber, info.LinePosition);
            if (reader.AttributeCount > MaximumAttributesPerElement ||
                attributeCount + reader.AttributeCount > MaximumAttributeCount)
                throw new XmlException("XML attribute count exceeds the preview limit.", null,
                    info.LineNumber, info.LinePosition);
            attributeCount += reader.AttributeCount;
        }
    }

    private static void CollectResources(XElement root, ProjectionState state)
    {
        foreach (var owner in root.DescendantsAndSelf()
                     .Where(element => element.Name.Namespace == Ui && IsResourceOwner(element.Name.LocalName)))
        {
            var ownerName = owner.Name.LocalName;
            var resourceProperties = owner.Elements().Where(child => IsResourcePropertyElement(child, ownerName)).ToArray();
            if (resourceProperties.Length == 0)
                continue;

            var scope = new ResourceScope();
            state.ResourceScopes[owner] = scope;
            foreach (var propertyElement in resourceProperties)
            {
                foreach (var attribute in propertyElement.Attributes())
                {
                    if (attribute.IsNamespaceDeclaration &&
                        attribute.Value is UiNamespace or XamlNamespace)
                        continue;
                    AddDiagnostic(state.Diagnostics, "warning",
                        $"Resource property attribute '{LimitDiagnosticText(attribute.Name.ToString())}' was ignored.", attribute);
                }

                foreach (var resource in propertyElement.Elements())
                {
                    var keyAttribute = resource.Attribute(Xaml + "Key");
                    var key = keyAttribute?.Value;
                    var validKey = key is not null && IsSafeName(key);
                    var hasOnlySafeAttributes = resource.Attributes().All(attribute =>
                        attribute.IsNamespaceDeclaration
                            ? attribute.Value is UiNamespace or XamlNamespace
                            : attribute.Name == Xaml + "Key");

                    var safeString = resource.Name == Xaml + "String" &&
                                     validKey &&
                                     !resource.HasElements &&
                                     hasOnlySafeAttributes;
                    var value = string.Concat(resource.Nodes().OfType<XText>().Select(node => node.Value));
                    if (safeString && value.Length <= MaximumPropertyTextLength &&
                        !value.Contains('{') && !value.Contains('}'))
                    {
                        if (!scope.TryAdd(key!, value))
                        {
                            AddDiagnostic(state.Diagnostics, "warning",
                                $"Duplicate or unsafe resource key '{LimitDiagnosticText(key!)}' was omitted.", resource);
                        }
                        continue;
                    }

                    AddDiagnostic(state.Diagnostics, "warning",
                        "Unsafe or unsupported resource definition was omitted.", resource);
                    if (validKey)
                        scope.MarkUnsafe(key!);
                }

                foreach (var text in propertyElement.Nodes().OfType<XText>().Where(text => !string.IsNullOrWhiteSpace(text.Value)))
                    AddDiagnostic(state.Diagnostics, "warning", "Unexpected text in a resource dictionary was omitted.", text);
            }
        }
    }

    private static bool TryResolveAttributeValue(
        XElement source,
        string value,
        ProjectionState state,
        out string resolvedValue,
        out string warning)
    {
        resolvedValue = value;
        warning = "";
        if (!value.Contains('{') && !value.Contains('}'))
            return true;

        if (!TryParseStaticResourceReference(value, out var key))
        {
            warning = "Non-literal markup expression was removed.";
            return false;
        }

        if (TryFindResource(source, key, state, out resolvedValue, out var isUnsafe))
            return true;

        warning = isUnsafe
            ? $"Unsafe or ambiguous StaticResource '{LimitDiagnosticText(key)}' was removed."
            : $"Missing StaticResource '{LimitDiagnosticText(key)}' was removed.";
        return false;
    }

    private static bool TryParseStaticResourceReference(string value, out string key)
    {
        key = "";
        var expression = value.Trim();
        if (expression.Length < 3 || expression[0] != '{' || expression[^1] != '}')
            return false;

        var parts = expression[1..^1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0] != "StaticResource" || !IsSafeName(parts[1]))
            return false;

        key = parts[1];
        return true;
    }

    private static bool TryFindResource(
        XElement source,
        string key,
        ProjectionState state,
        out string value,
        out bool isUnsafe)
    {
        for (XElement? current = source; current is not null; current = current.Parent)
        {
            if (!state.ResourceScopes.TryGetValue(current, out var scope))
                continue;
            if (scope.UnsafeKeys.Contains(key))
            {
                value = "";
                isUnsafe = true;
                return false;
            }
            if (scope.Values.TryGetValue(key, out value!))
            {
                isUnsafe = false;
                return true;
            }
        }

        value = "";
        isUnsafe = false;
        return false;
    }

    private static bool IsResourceOwner(string ownerName) =>
        ownerName is "Application" or "Window" or "ScrollableWindow" or "Desktop" or "Label" or "Button" or
            "CheckBox" or "RadioGroup" or "RadioButton" or "Field" or "PasswordField" or "Spinner" or
            "ProgressBar" or "Text" or "Panel" or "SplitPane" or "ComboBox" or "List" or "TreeView";

    private static bool IsResourcePropertyElement(XElement element, string ownerName)
    {
        if (element.Name.Namespace != Ui)
            return false;
        return ownerName == "ScrollableWindow"
            ? element.Name.LocalName is "ScrollableWindow.Resources" or "Window.Resources"
            : element.Name.LocalName == $"{ownerName}.Resources";
    }

    private static bool TryNormalizePropertyValue(string elementName, string propertyName, string value, out string normalized)
    {
        normalized = value;
        if (propertyName is "Text" or "Title" or "Content")
            return value.Length <= MaximumPropertyTextLength;

        if (propertyName is "X" or "Y")
            return TryBoundedInt(value, -MaximumCoordinate, MaximumCoordinate, out normalized);

        if (propertyName is "Width" or "Height")
            return TryBoundedInt(value, 1, MaximumLayoutSize, out normalized);

        if (propertyName is "MinimumWidth" or "MinimumHeight")
            return TryBoundedInt(value, 1, MaximumLayoutSize, out normalized);

        if (propertyName is "MaximumWidth" or "MaximumHeight")
            return TryBoundedInt(value, 0, MaximumLayoutSize, out normalized);

        if ((propertyName is "VerticalValue" or "HorizontalValue") && elementName == "ScrollableWindow")
            return TryBoundedInt(value, 0, 100, out normalized);

        if (propertyName == "Bounds")
        {
            var parts = value.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 4 ||
                !TryBoundedInt(parts[0], -MaximumCoordinate, MaximumCoordinate, out var x) ||
                !TryBoundedInt(parts[1], -MaximumCoordinate, MaximumCoordinate, out var y) ||
                !TryBoundedInt(parts[2], 1, MaximumLayoutSize, out var width) ||
                !TryBoundedInt(parts[3], 1, MaximumLayoutSize, out var height))
                return false;
            normalized = string.Join(",", new[]
            {
                x.ToString(CultureInfo.InvariantCulture),
                y.ToString(CultureInfo.InvariantCulture),
                width.ToString(CultureInfo.InvariantCulture),
                height.ToString(CultureInfo.InvariantCulture)
            });
            return true;
        }

        if ((propertyName is "Minimum" or "Maximum" or "Value") && elementName == "ProgressBar")
            return TryBoundedInt(value, -1_000_000, 1_000_000, out normalized);

        if (propertyName == "SelectedIndex")
            return TryBoundedInt(value, -1, 1_000, out normalized);

        if (propertyName == "Selected")
            return TryBoundedInt(value, 0, 1_000, out normalized);

        if (propertyName is "MaxValuesHeight" or "Split")
            return TryBoundedInt(value, 0, MaximumLayoutSize, out normalized);

        if (propertyName == "LineSpacing")
            return TryBoundedInt(value, 0, 100, out normalized);

        if (propertyName is "Centered" or "Resizable" or "Modal" or "CloseBox" or "ZoomBox" or "HideOnClose"
            or "AbsolutePosition" or "ConfirmExit" or "HideMenuBar" or "HideStatusBar" or "SmartPlacement"
            or "Visible" or "Enabled" or "ShowShadow" or "Checked" or "RequiresSelection" or "Fixed"
            or "InsertMode" or "IsSelected" or "Vertical" or "LimitToListValue" or "IsExpanded"
            or "IsExpandable" or "IsSelectable" or "Checkable" or "HasVerticalScroller" or "HasHorizontalScroller")
        {
            if (!bool.TryParse(value, out var boolean))
                return false;
            normalized = boolean ? "True" : "False";
            return true;
        }

        if (propertyName == "Orientation")
            return TryEnum(value, ["Horizontal", "Vertical"], out normalized);

        if (propertyName == "Key" && elementName == "StatusKey")
            return TryKeyGesture(value, out normalized);

        if (propertyName == "Justification")
            return TryEnum(value, ["None", "Left", "Center", "Right", "Full"], out normalized);

        if (propertyName == "TitlePosition")
            return TryEnum(value, ["TopLeft", "Top", "TopRight", "BottomLeft", "Bottom", "BottomRight"], out normalized);

        if (propertyName == "BorderStyle")
            return TryEnum(value, ["None", "Single", "Double", "SingleVDoubleH", "SingleHDoubleV", "Round"], out normalized);

        if (propertyName == "AnchorLayout.Anchor")
        {
            var parts = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var allowed = new HashSet<string>(["None", "Left", "Top", "Right", "Bottom", "TopLeft", "All"], StringComparer.OrdinalIgnoreCase);
            if (parts.Length == 0 || parts.Any(part => !allowed.Contains(part)) ||
                parts.Distinct(StringComparer.OrdinalIgnoreCase).Count() != parts.Length)
                return false;
            normalized = string.Join(", ", parts.Select(part =>
                allowed.First(allowedPart => allowedPart.Equals(part, StringComparison.OrdinalIgnoreCase))));
            return true;
        }

        return false;
    }

    private static bool TryBoundedInt(string value, int minimum, int maximum, out string normalized)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < minimum || parsed > maximum)
        {
            normalized = value;
            return false;
        }

        normalized = parsed.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryEnum(string value, IReadOnlyList<string> allowed, out string normalized)
    {
        var match = allowed.FirstOrDefault(option => option.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase));
        normalized = match ?? value;
        return match is not null;
    }

    private static bool TryKeyGesture(string value, out string normalized)
    {
        normalized = value;
        if (value.Length is 0 or > 64)
            return false;

        var parts = value.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Any(part => part.Length == 0))
            return false;

        var modifiers = new List<string>(3);
        var canonicalModifiers = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < parts.Length - 1; index++)
        {
            var modifier = parts[index].ToLowerInvariant() switch
            {
                "ctrl" or "control" => "Ctrl",
                "alt" or "meta" => "Alt",
                "shift" => "Shift",
                _ => null
            };
            if (modifier is null || !canonicalModifiers.Add(modifier))
                return false;
            modifiers.Add(modifier);
        }

        var key = parts[^1];
        var specialKeys = Set(
            "space", "plus", "minus", "enter", "return", "esc", "escape", "tab", "backtab",
            "backspace", "bksp", "ins", "insert", "del", "delete", "home", "end", "pgup",
            "pageup", "pgdn", "pagedown", "up", "down", "left", "right");
        var validKey = specialKeys.Contains(key.ToLowerInvariant()) ||
                       key.Length is 2 or 3 && (key[0] is 'F' or 'f') &&
                       int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var functionKey) &&
                       functionKey is >= 1 and <= 12;

        if (!validKey && Rune.TryGetRuneAt(key, 0, out var rune))
            validKey = rune.Utf16SequenceLength == key.Length && !Rune.IsControl(rune);
        if (!validKey)
            return false;

        modifiers.Add(key);
        normalized = string.Join("+", modifiers);
        return true;
    }

    private static bool HasAnchorableTarget(string elementName) => elementName is
        "Window" or "ScrollableWindow" or "Desktop" or "Label" or "Button" or "CheckBox" or "RadioGroup" or "RadioButton" or
        "Field" or "PasswordField" or "Spinner" or "ProgressBar" or "Text" or "Panel" or
        "SplitPane" or "ComboBox" or "List" or "TreeView";

    private static string LimitDiagnosticText(string value) =>
        value.Length <= 128 ? value : value[..128] + "…";

    private static bool IsSafeName(string name) =>
        name.Length is > 0 and <= 128 &&
        (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
        name.Skip(1).All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-');

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);

    private static string EscapeAttribute(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal)
            .Replace("\r", "&#xD;", StringComparison.Ordinal)
            .Replace("\n", "&#xA;", StringComparison.Ordinal)
            .Replace("\t", "&#x9;", StringComparison.Ordinal);

    private static string EscapeText(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    private static (int Line, int Column) GetLocation(XObject node)
    {
        if (node is IXmlLineInfo info && info.HasLineInfo())
            return (info.LineNumber, info.LinePosition);
        return (1, 1);
    }

    private static void AddDiagnostic(List<PreviewDiagnostic> diagnostics, string severity, string message, XObject? node)
    {
        var (line, column) = node is null ? (1, 1) : GetLocation(node);
        diagnostics.Add(new PreviewDiagnostic(severity, message, line, column));
    }

    private sealed class ProjectionState(List<PreviewDiagnostic> diagnostics)
    {
        public List<PreviewDiagnostic> Diagnostics { get; } = diagnostics;
        public Dictionary<int, (int Line, int Column)> SourceLineMap { get; } = [];
        public Dictionary<XElement, (int Line, int Column)> SourceLocations { get; } = [];
        public Dictionary<XElement, ResourceScope> ResourceScopes { get; } = [];
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);
        public int ElementCount { get; set; }
        public int OutputLine { get; set; } = 1;
    }

    private sealed class ResourceScope
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
        public HashSet<string> UnsafeKeys { get; } = new(StringComparer.Ordinal);
        private HashSet<string> SeenKeys { get; } = new(StringComparer.Ordinal);

        public bool TryAdd(string key, string value)
        {
            if (!SeenKeys.Add(key))
            {
                Values.Remove(key);
                UnsafeKeys.Add(key);
                return false;
            }

            if (UnsafeKeys.Contains(key))
                return false;

            Values.Add(key, value);
            return true;
        }

        public void MarkUnsafe(string key)
        {
            SeenKeys.Add(key);
            Values.Remove(key);
            UnsafeKeys.Add(key);
        }
    }
}
