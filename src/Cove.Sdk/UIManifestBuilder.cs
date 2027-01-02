using Cove.Plugins;
using System.Text.Json;

namespace Cove.Sdk;

/// <summary>
/// Fluent builder for constructing a <see cref="UIManifest"/>.
/// Use this in your extension's <see cref="IUIExtension.GetUIManifest"/> implementation
/// for readable, chainable manifest definitions.
/// </summary>
public class UIManifestBuilder
{
    private static readonly IReadOnlyDictionary<string, string> CanonicalCriterionModifiers =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["equals"] = "EQUALS",
            ["notequals"] = "NOT_EQUALS",
            ["greaterthan"] = "GREATER_THAN",
            ["lessthan"] = "LESS_THAN",
            ["includes"] = "INCLUDES",
            ["excludes"] = "EXCLUDES",
            ["includesall"] = "INCLUDES_ALL",
            ["excludesall"] = "EXCLUDES_ALL",
            ["isnull"] = "IS_NULL",
            ["notnull"] = "NOT_NULL",
            ["between"] = "BETWEEN",
            ["notbetween"] = "NOT_BETWEEN",
            ["matchesregex"] = "MATCHES_REGEX",
            ["notmatchesregex"] = "NOT_MATCHES_REGEX",
        };

    private readonly UIManifest _manifest = new();
    private readonly string _extensionId;

    public UIManifestBuilder(string extensionId)
    {
        _extensionId = extensionId;
    }

    /// <summary>Set the JS bundle URL for this extension's frontend module.</summary>
    public UIManifestBuilder WithJsBundle(string url)
    {
        _manifest.JsBundleUrl = url;
        return this;
    }

    /// <summary>Set the CSS bundle URL.</summary>
    public UIManifestBuilder WithCssBundle(string url)
    {
        _manifest.CssBundleUrl = url;
        return this;
    }

    /// <summary>Set the frontend runtime version (e.g. "v1").</summary>
    public UIManifestBuilder WithRuntimeVersion(string version)
    {
        _manifest.FrontendRuntimeVersion = version;
        return this;
    }

    /// <summary>
    /// Advertise an interactive login method on Cove's unauthenticated login page. Cove renders the
    /// label and local start URL; the extension owns the external protocol flow.
    /// </summary>
    public UIManifestBuilder AddLoginMethod(
        string id,
        string label,
        string startUrl,
        int order = 100) => AddLoginMethod(id, label, startUrl, order, null, true);

    /// <summary>Advertise a login method that also supports explicit account linking.</summary>
    public UIManifestBuilder AddLoginMethod(
        string id,
        string label,
        string startUrl,
        int order,
        string? linkStartUrl) => AddLoginMethod(id, label, startUrl, order, linkStartUrl, true);

    /// <summary>
    /// Advertise an external authentication method, optionally hiding it from the login page while
    /// retaining its account-link action (for example, transparent trusted-proxy authentication).
    /// </summary>
    public UIManifestBuilder AddLoginMethod(
        string id,
        string label,
        string startUrl,
        int order,
        string? linkStartUrl,
        bool showOnLoginPage)
    {
        _manifest.LoginMethods.Add(new ExtensionLoginMethod(
            id,
            label,
            startUrl,
            order,
            _extensionId,
            linkStartUrl)
        {
            ShowOnLoginPage = showOnLoginPage,
        });
        return this;
    }

    /// <summary>
    /// Register a full page route.
    /// </summary>
    /// <remarks>
    /// The registered component may also receive one child segment: a non-numeric child as
    /// <c>slug</c>, or a positive numeric child as <c>id</c>. Cove does not route deeper child paths.
    /// </remarks>
    public UIManifestBuilder AddPage(
        string route,
        string label,
        string componentName,
        string? icon = null,
        string? detailRoute = null,
        bool showInNav = true,
        int navOrder = 100)
    {
        _manifest.Pages.Add(new UIPageDefinition(
            route, label, icon, detailRoute, showInNav, navOrder,
            ComponentName: componentName, ExtensionId: _extensionId));
        return this;
    }

    /// <summary>Add a page definition while binding ownership to this extension.</summary>
    public UIManifestBuilder AddPage(UIPageDefinition page)
    {
        ArgumentNullException.ThrowIfNull(page);
        _manifest.Pages.Add(page with { ExtensionId = _extensionId });
        return this;
    }

    /// <summary>Inject a component or HTML into a named slot.</summary>
    public UIManifestBuilder AddSlot(
        string slot,
        string componentName,
        string? id = null,
        int order = 100)
    {
        _manifest.Slots.Add(new UISlotContribution(
            id ?? $"{_extensionId}:{slot}",
            slot,
            _extensionId,
            "component",
            componentName,
            Order: order));
        return this;
    }

    /// <summary>Add a tab to an entity detail page.</summary>
    public UIManifestBuilder AddTab(
        string pageType,
        string key,
        string label,
        string componentName,
        int order = 100,
        string? countEndpoint = null,
        string? icon = null,
        string[]? manualContexts = null)
    {
        _manifest.Tabs.Add(new UITabContribution(key, label, pageType, _extensionId, componentName, order, countEndpoint, icon, manualContexts));
        return this;
    }

    /// <summary>Add a tab definition while binding ownership to this extension.</summary>
    public UIManifestBuilder AddTab(UITabContribution tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        _manifest.Tabs.Add(tab with { ExtensionId = _extensionId });
        return this;
    }

    /// <summary>Add a pane to a page zone.</summary>
    public UIManifestBuilder AddPane(
        string pageType,
        string zone,
        string componentName,
        string? label = null,
        int order = 100)
    {
        _manifest.Panes.Add(new UIPaneContribution(
            $"{_extensionId}:{zone}", pageType, zone, _extensionId, componentName, label, order));
        return this;
    }

    /// <summary>Add a widget to the personal dashboard catalog.</summary>
    public UIManifestBuilder AddDashboardWidget(
        string id,
        string label,
        string componentName,
        DashboardWidgetPresentation defaultPresentation = DashboardWidgetPresentation.Flow,
        DashboardWidgetPresentation[]? supportedPresentations = null,
        string? editorComponentName = null,
        string? description = null,
        string? icon = null,
        JsonElement? defaultConfiguration = null,
        bool allowMultiple = true,
        int order = 100)
    {
        return AddDashboardWidget(new UIDashboardWidgetContribution(
            id, label, _extensionId, componentName, editorComponentName, description, icon,
            defaultConfiguration, allowMultiple, order)
        {
            SupportedPresentations = supportedPresentations ?? [DashboardWidgetPresentation.Flow],
            DefaultPresentation = defaultPresentation,
        });
    }

    /// <summary>Add a dashboard widget definition while binding ownership to this extension.</summary>
    public UIManifestBuilder AddDashboardWidget(UIDashboardWidgetContribution widget)
    {
        ArgumentNullException.ThrowIfNull(widget);
        ArgumentNullException.ThrowIfNull(widget.SupportedPresentations);
        if (widget.SupportedPresentations.Length == 0
            || widget.SupportedPresentations.Any(presentation => !Enum.IsDefined(presentation))
            || widget.SupportedPresentations.Distinct().Count() != widget.SupportedPresentations.Length)
        {
            throw new ArgumentException("Dashboard widgets must declare one or more unique supported presentations.", nameof(widget));
        }
        if (!widget.SupportedPresentations.Contains(widget.DefaultPresentation))
            throw new ArgumentException("The default dashboard widget presentation must be supported.", nameof(widget));
        _manifest.DashboardWidgets.Add(widget with { ExtensionId = _extensionId });
        return this;
    }

    /// <summary>Expose a UI-consumable feature capability.</summary>
    public UIManifestBuilder AddFeature(string key, Dictionary<string, string>? options = null)
    {
        _manifest.Features.Add(new UIFeatureDefinition(key, _extensionId, options));
        return this;
    }

    /// <summary>Override a host component.</summary>
    public UIManifestBuilder OverrideComponent(
        string targetComponent,
        string componentName,
        int priority = 100)
    {
        _manifest.ComponentOverrides.Add(new UIComponentOverride(targetComponent, _extensionId, componentName, priority));
        return this;
    }

    /// <summary>Add an action (toolbar, context menu, or bulk).</summary>
    public UIManifestBuilder AddAction(
        string id,
        string label,
        string actionType,
        string[] entityTypes,
        string? icon = null,
        string? apiEndpoint = null,
        string? handlerName = null,
        int order = 100,
        bool suppressSuccessAlert = false)
    {
        _manifest.Actions.Add(new ExtensionAction(id, label, _extensionId, actionType, entityTypes, icon, apiEndpoint, handlerName, order, SuppressSuccessAlert: suppressSuccessAlert));
        return this;
    }

    /// <summary>Add a configurable keyboard action backed by a frontend handler or API endpoint.</summary>
    public UIManifestBuilder AddKeyboardAction(
        string id,
        string label,
        string[] defaultBindings,
        UIKeyboardActionScope[] scopes,
        string? description = null,
        string? group = null,
        string? handlerName = null,
        string? apiEndpoint = null,
        int order = 100,
        bool repeatable = false,
        bool allowInEditable = false,
        string? requiredPermission = null)
    {
        _manifest.KeyboardActions.Add(new UIKeyboardAction(
            id, label, _extensionId, defaultBindings, scopes, description, group, handlerName,
            apiEndpoint, order, repeatable, allowInEditable, requiredPermission));
        return this;
    }

    /// <summary>Add an immutable data-only keyboard shortcut preset.</summary>
    public UIManifestBuilder AddKeyboardShortcutPreset(
        string id,
        string name,
        Dictionary<string, string[]> bindings,
        string unmappedActions = "unbound",
        string? description = null,
        string? author = null,
        string? version = null,
        string? basePresetId = null,
        int order = 100)
    {
        _manifest.KeyboardShortcutPresets.Add(new UIKeyboardShortcutPreset(
            1, id, name, _extensionId, unmappedActions, bindings, description, author, version, basePresetId, order));
        return this;
    }

    /// <summary>Add an action that is visible only when the current principal has the required permission.</summary>
    public UIManifestBuilder AddAction(
        string id,
        string label,
        string actionType,
        string[] entityTypes,
        string? icon,
        string? apiEndpoint,
        string? handlerName,
        int order,
        string requiredPermission,
        bool suppressSuccessAlert = false)
    {
        _manifest.Actions.Add(new ExtensionAction(id, label, _extensionId, actionType, entityTypes, icon, apiEndpoint, handlerName, order, SuppressSuccessAlert: suppressSuccessAlert)
        {
            RequiredPermission = requiredPermission,
        });
        return this;
    }

    /// <summary>Add a settings panel.</summary>
    public UIManifestBuilder AddSettingsPanel(UISettingsPanel panel)
    {
        _manifest.SettingsPanels.Add(panel);
        return this;
    }

    /// <summary>Add a dedicated tab within the Extensions settings group.</summary>
    public UIManifestBuilder AddSettingsTab(UISettingsTab tab)
    {
        _manifest.SettingsTabs.Add(tab);
        return this;
    }

    /// <summary>Add a dedicated tab within the Extensions settings group.</summary>
    public UIManifestBuilder AddSettingsTab(
        string key,
        string label,
        int order = 100,
        string? icon = null,
        string? parentTabKey = null,
        string? description = null,
        string[]? searchKeywords = null,
        string[]? aliases = null)
    {
        _manifest.SettingsTabs.Add(new UISettingsTab(
            key,
            label,
            _extensionId,
            order,
            icon,
            parentTabKey,
            description,
            searchKeywords,
            aliases));
        return this;
    }

    /// <summary>
    /// Add a dedicated settings tab with an explicit layout. The tab's content comes from the panels
    /// that target it (see <see cref="AddSettingsSection"/>) exactly like the default overload;
    /// <paramref name="layout"/> only controls how the host renders them — stacked in cards
    /// (<see cref="SettingsTabLayout.Panels"/>) or full-width with no card chrome
    /// (<see cref="SettingsTabLayout.Page"/>).
    /// </summary>
    /// <remarks>
    /// A separate overload rather than an added parameter on the overload above: appending an optional
    /// parameter to an existing public method is source- but not binary-compatible, so it would break
    /// extensions already compiled against the prior signature. <paramref name="layout"/> is required
    /// here so the two overloads never resolve ambiguously.
    /// </remarks>
    public UIManifestBuilder AddSettingsTab(
        string key,
        string label,
        SettingsTabLayout layout,
        int order = 100,
        string? icon = null,
        string? parentTabKey = null,
        string? description = null,
        string[]? searchKeywords = null,
        string[]? aliases = null)
    {
        _manifest.SettingsTabs.Add(new UISettingsTab(
            key,
            label,
            _extensionId,
            order,
            icon,
            parentTabKey,
            description,
            searchKeywords,
            aliases)
        {
            Layout = layout,
        });
        return this;
    }

    /// <summary>Add a settings panel to a specific settings tab (e.g. "library", "interface").</summary>
    public UIManifestBuilder AddSettingsSection(
        string targetTab,
        string label,
        string componentName,
        string? id = null,
        int order = 100,
        string? targetSection = null)
    {
        _manifest.SettingsPanels.Add(new UISettingsPanel(
            id ?? $"{_extensionId}:{targetTab}",
            label,
            _extensionId,
            componentName,
            order,
            targetTab,
            targetSection));
        return this;
    }

    /// <summary>Add an in-app tutorial/manual topic with one or more slides.</summary>
    public UIManifestBuilder AddTutorialTopic(
        string id,
        string title,
        string? description = null,
        string[]? pages = null,
        string[]? contexts = null,
        IEnumerable<UITutorialSlide>? slides = null,
        int order = 100,
        string? parentTopicId = null)
    {
        _manifest.TutorialTopics.Add(new UITutorialTopic(
            Id: id,
            Title: title,
            Description: description,
            Pages: pages,
            Contexts: contexts,
            ExtensionId: _extensionId,
            Order: order,
            Slides: slides?.ToList() ?? [],
            ParentTopicId: parentTopicId));
        return this;
    }

    /// <summary>
    /// Group personal filters and sorts under My Activity. Other declarations default to Library.
    /// This only affects presentation. The provider remains responsible for user scoping.
    /// </summary>
    public UIManifestBuilder AddMyActivity(Action<UIManifestBuilder> configure)
    {
        var filters = _manifest.ListFilters;
        var sorts = _manifest.ListSorts;
        var firstFilter = filters.Count;
        var firstSort = sorts.Count;
        configure(this);
        for (var i = firstFilter; i < filters.Count; i++)
            filters[i] = filters[i] with { Category = "activity" };
        for (var i = firstSort; i < sorts.Count; i++)
            sorts[i] = sorts[i] with { Category = "activity" };
        return this;
    }

    /// <summary>Add a first-class advanced filter row backed by an existing object-filter key.</summary>
    public UIManifestBuilder AddListFilter(
        string entityType,
        string id,
        string label,
        string criterionType,
        string filterKey,
        int order = 100,
        string? entityReferenceType = null,
        IEnumerable<string>? modifiers = null,
        IEnumerable<UIListFilterOption>? options = null)
    {
        _manifest.ListFilters.Add(new UIListFilterContribution(
            id,
            entityType,
            label,
            criterionType,
            _extensionId,
            FilterKey: filterKey,
            EntityReferenceType: entityReferenceType,
            Modifiers: modifiers?.ToList(),
            Options: options?.ToList(),
            Order: order));
        return this;
    }

    /// <summary>Add a first-class advanced filter row backed by a persisted custom field.</summary>
    public UIManifestBuilder AddCustomFieldListFilter(
        string entityType,
        string id,
        string label,
        string customFieldKey,
        string customFieldType,
        string? criterionType = null,
        int order = 100,
        string? entityReferenceType = null,
        IEnumerable<string>? modifiers = null,
        IEnumerable<UIListFilterOption>? options = null)
    {
        _manifest.ListFilters.Add(new UIListFilterContribution(
            id,
            entityType,
            label,
            criterionType ?? customFieldType,
            _extensionId,
            CustomFieldKey: customFieldKey,
            CustomFieldType: customFieldType,
            EntityReferenceType: entityReferenceType,
            Modifiers: modifiers?.ToList(),
            Options: options?.ToList(),
            Order: order));
        return this;
    }

    /// <summary>
    /// Add a first-class advanced filter resolved by this extension's backend provider.
    /// </summary>
    public UIManifestBuilder AddExtensionListFilter(
        string entityType,
        string id,
        string label,
        string criterionType,
        string filterId,
        int order = 100,
        IEnumerable<string>? modifiers = null,
        IEnumerable<UIListFilterOption>? options = null)
        => AddExecutableListFilter(entityType, id, label, criterionType, filterId, entityReferenceType: null, order, modifiers, options);

    /// <summary>
    /// Add an entity-picker filter (for example tags or performers) resolved by this extension's
    /// backend provider. The provider receives the criterion's value as one JSON object:
    /// <c>{"value":[ids],"excludes":[ids],"depth":-1}</c>, where <c>excludes</c> and <c>depth</c>
    /// are optional and <c>depth</c> -1 asks for every descendant. Null modifiers carry no IDs.
    /// Omitting <paramref name="modifiers"/> offers includes, includes all, excludes, is null and
    /// not null. Requires a Cove host that executes multi-ID extension filters.
    /// </summary>
    public UIManifestBuilder AddExtensionEntityListFilter(
        string entityType,
        string id,
        string label,
        string entityReferenceType,
        string filterId,
        int order = 100,
        IEnumerable<string>? modifiers = null)
    {
        if (string.IsNullOrWhiteSpace(entityReferenceType))
            throw new ArgumentException("Entity filter reference type is required.", nameof(entityReferenceType));
        return AddExecutableListFilter(
            entityType,
            id,
            label,
            "multiid",
            filterId,
            entityReferenceType.Trim().ToLowerInvariant(),
            order,
            modifiers ?? ["INCLUDES", "INCLUDES_ALL", "EXCLUDES", "IS_NULL", "NOT_NULL"],
            options: null);
    }

    private UIManifestBuilder AddExecutableListFilter(
        string entityType,
        string id,
        string label,
        string criterionType,
        string filterId,
        string? entityReferenceType,
        int order,
        IEnumerable<string>? modifiers,
        IEnumerable<UIListFilterOption>? options)
    {
        if (string.IsNullOrWhiteSpace(entityType))
            throw new ArgumentException("Executable extension filter entity type is required.", nameof(entityType));
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Executable extension filter ID is required.", nameof(id));
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Executable extension filter label is required.", nameof(label));
        if (string.IsNullOrWhiteSpace(criterionType))
            throw new ArgumentException("Executable extension filter criterion type is required.", nameof(criterionType));
        if (string.IsNullOrWhiteSpace(filterId))
            throw new ArgumentException("Executable extension backend filter ID is required.", nameof(filterId));

        var normalizedModifiers = modifiers?
            .Select(modifier => modifier?.Trim())
            .Where(modifier => !string.IsNullOrWhiteSpace(modifier))
            .Select(modifier => NormalizeCriterionModifier(modifier!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _manifest.ListFilters.Add(new UIListFilterContribution(
            id.Trim(),
            entityType.Trim().ToLowerInvariant(),
            label.Trim(),
            criterionType.Trim().ToLowerInvariant(),
            _extensionId,
            EntityReferenceType: entityReferenceType,
            Modifiers: normalizedModifiers,
            Options: options?.ToList(),
            Order: order)
        {
            FilterId = filterId.Trim(),
        });
        return this;
    }

    private static string NormalizeCriterionModifier(string modifier)
    {
        var compact = string.Concat(modifier.Where(char.IsLetterOrDigit));
        return CanonicalCriterionModifiers.GetValueOrDefault(compact, modifier);
    }

    /// <summary>Add a first-class sort option backed by an existing backend sort key.</summary>
    public UIManifestBuilder AddListSort(
        string entityType,
        string id,
        string label,
        string sortKey,
        int order = 100)
    {
        _manifest.ListSorts.Add(new UIListSortContribution(id, entityType, label, _extensionId, SortKey: sortKey, Order: order));
        return this;
    }

    /// <summary>Add a first-class sort option backed by a persisted custom field.</summary>
    public UIManifestBuilder AddCustomFieldListSort(
        string entityType,
        string id,
        string label,
        string customFieldKey,
        string customFieldType,
        int order = 100)
    {
        _manifest.ListSorts.Add(new UIListSortContribution(
            id,
            entityType,
            label,
            _extensionId,
            CustomFieldKey: customFieldKey,
            CustomFieldType: customFieldType,
            Order: order));
        return this;
    }

    /// <summary>Build the final manifest.</summary>
    public UIManifest Build() => _manifest;
}
