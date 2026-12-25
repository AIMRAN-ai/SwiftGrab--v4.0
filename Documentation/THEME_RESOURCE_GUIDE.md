# SwiftGrab Theme & Resource System Guide

## Overview

SwiftGrab uses a professionally structured theme system with three tiers:

1. **Consolidated Theme** (`Styles/ConsolidatedTheme.xaml`) - Authoritative source of truth
2. **Custom Theme Extensions** (`Styles/DarkTheme.xaml`, etc.) - App-specific branding
3. **Runtime Theme Service** (`Services/ThemeService.cs`) - Dynamic application

## Architecture

### Resource Dictionary Merge Order (App.xaml)

```xml
1. ConsolidatedTheme.xaml          ← AUTHORITATIVE (base palette, component styles)
2. MaterialDesign3.xaml            ← Semantic tokens (MD3.Light.*, MD3.Dark.*)
3. MaterialDesign3Controls.xaml    ← MD3 component templates
4. MahApps.Metro controls/fonts    ← Window chrome and fonts
5. MahApps.Metro Dark.Blue theme   ← MahApps theme variant
6. UnifiedTitleBar.xaml            ← Title bar branding
7. DarkTheme.xaml                  ← App-specific extensions (references ConsolidatedTheme)
8. FuturisticStyles.xaml           ← Neon/holographic effects
9. CinematicControls.xaml          ← Cinema depth effects
10. Tilt3DButtonStyle_Fixed.xaml   ← 3D button interactions
11. EnhancedControls.xaml          ← Progress bars, advanced controls
12. AboutDeveloperStyles.xaml      ← Developer profile animations
13. ExtensionStyles.xaml           ← Browser extension UI
```

**Key Principle**: Later dictionaries override earlier ones intentionally. ConsolidatedTheme defines base palette; later dictionaries extend or specialize it.

## Resource Organization

### ConsolidatedTheme.xaml Structure

#### Section 1: Base Theme Palette
```xaml
Theme.Surface.Primary/Secondary/Tertiary     ← Backgrounds
Theme.Text.Primary/Secondary/Tertiary         ← Text colors
Theme.Accent.Cyan/Magenta/Purple/Orange/Blue ← Accent colors
Theme.Window.Background/Foreground/Border     ← Window chrome
Theme.Control.Disabled                        ← Disabled state color
```

#### Section 2: Brushes
- **Solid Color Brushes** - Direct color references (e.g., `Theme.Brush.Surface.Primary`)
- **Gradient Brushes** - Title bar, logo, holographic, glassmorphism effects
- **Radial Glows** - Cyan, magenta, purple glow effects

#### Section 3: Component Styles
- `Theme.Button.Primary` - Filled button (primary actions)
- `Theme.Button.Secondary` - Outlined button (secondary actions)
- `Theme.TitleBar.WindowControlButton` - Window control buttons (min/max/close)

#### Section 4: Compatibility Aliases
Maps old resource keys to new ConsolidatedTheme resources for backward compatibility:
- `MD3.Dark.Surface.Brush` → `Theme.Surface.Primary`
- `AccentBrush` → `Theme.Accent.Cyan`
- `UnifiedTitleBarGlow` → `Theme.Accent.Cyan`

### Theme Initialization Sequence

#### Startup Order (App.OnStartup)

```
1. WPF Rendering Capability Check
2. ServiceCollection Configuration
3. DI Service Provider Build
4. Logger Service Initialization
5. Prerequisites Validation
6. Window Management System Init
7. Rust Engine Initialization (optional)
8. Torrent Service Init
9. StreamCapture NativeMessagingHost Init
10. System Tray Init
11. MainWindow Creation (from DI)
12. ✓ CRITICAL: ThemeInitializer.InitializeThemeSynchronously()
	- Validate all critical resources
	- Get theme service (with fallback)
	- Load saved settings
	- Apply theme and accent
	- Set MainWindow colors explicitly
	- Log resource state
13. MainWindow.Show()
```

**Critical Timing**: Theme MUST be initialized between MainWindow creation and Show(). This prevents blank/white UI.

### Resource Validation (ResourceValidator.cs)

Validates 16 critical resources before theme application:

**Material Design 3 (CRITICAL for MainWindow background)**
- `MD3.Dark.Surface.Brush`
- `MD3.Dark.Surface.Container.Brush`
- `MD3.Dark.OnSurface.Brush`
- `MD3.Dark.OnSurfaceVariant.Brush`

**MahApps Theme (CRITICAL for window chrome)**
- `MahApps.Brushes.Accent`
- `MahApps.Brushes.ThemeForeground`

**SwiftGrab Custom (CRITICAL for branding)**
- `TitleBarLogoGlow`, `TitleBarLogoBorder`, `TitleBarBackground`
- `PremiumLogoFrame`, `LogoImageStyle`, `LogoBrandingText`
- `LogoSubtitleStyle`, `LogoBadgeStyle`, `LogoBadgeTextStyle`
- `BorderColor`

### Fallback System

If a resource is missing or null:

1. **GetBrushWithFallback()** returns Material Design 3 dark color
   ```csharp
   "MD3.Dark.Surface.Brush" → RGB(32, 32, 32)        // Dark surface
   "TitleBarLogoGlow"       → ARGB(200, 0, 255, 255) // Cyan glow
   ```

2. **Settings Fallback** - Hardcoded default AppSettings if loading fails
   ```csharp
   Theme = ThemeMode.Dark
   AccentColor = AccentColor.Teal
   ThemeStyle = ThemeRenderStyle.Acrylic
   ```

3. **Exception Fallback** - EmergencyFallback() applies basic Material Design 3 colors

## Adding New Resources

### Procedure

1. **Define in ConsolidatedTheme.xaml**
   ```xaml
   <!-- Add to appropriate section (1-5) -->
   <SolidColorBrush x:Key="Theme.CustomBrush" Color="#FF00D4AA" />
   ```

2. **Reference in specialized dictionaries**
   ```xaml
   <!-- In DarkTheme.xaml or other extensions -->
   <SolidColorBrush x:Key="CustomControl.Background" 
					Color="{DynamicResource Theme.Accent.Cyan}" />
   ```

3. **Use in XAML or C# code**
   ```xaml
   <!-- XAML -->
   <Border Background="{StaticResource Theme.CustomBrush}" />

   <!-- C# -->
   var brush = (Brush)Application.Current.Resources["Theme.CustomBrush"];
   ```

### Best Practices

✓ **DO:**
- Reference ConsolidatedTheme resources via `DynamicResource` for runtime changes
- Add compatibility aliases if old code references different key names
- Group related resources together (all accent colors, all backgrounds, etc.)
- Use `StaticResource` for constants, `DynamicResource` for theme-aware values
- Document resource purposes and dependencies

✗ **DON'T:**
- Define colors directly in control styles (use brush resources)
- Duplicate color definitions across multiple XAML files
- Mix hardcoded colors with resource references
- Create new resource dictionaries without clear purpose
- Reference resources that don't exist (no fallback will help)

## Debugging Theme Issues

### Diagnostics

1. **Enable Debug Output**
   ```csharp
   // In Visual Studio: Debug → Windows → Output
   // Category: "ThemeInitializer" or "ResourceValidator"
   ```

2. **Check Startup Log**
   ```
   %LOCALAPPDATA%\SwiftGrab\startup.log
   ```

3. **Verify Resource Dictionary Loading**
   ```csharp
   ResourceValidator.LogResourceDictionaryStatus();  // Prints all merged dictionaries
   ```

### Common Issues

**Issue: Blank/White UI**
- **Cause**: Theme not initialized before MainWindow.Show()
- **Fix**: Verify ThemeInitializer.InitializeThemeSynchronously() is called in correct sequence

**Issue: Wrong colors in theme**
- **Cause**: Resource override in merge order
- **Fix**: Check merge order in App.xaml; later dictionaries override earlier ones

**Issue: Missing resource error**
- **Cause**: Resource not defined in any merged dictionary
- **Fix**: Add to ConsolidatedTheme.xaml or appropriate specialized dictionary

**Issue: DynamicResource not updating**
- **Cause**: Theme changed at runtime but UI didn't refresh
- **Fix**: Trigger property changed notification via ThemeService.OnPropertyChanged()

## Performance Considerations

- **Lazy Loading**: ResourceDictionaries loaded on-demand
- **Merge Order**: Alphabetical by (general to specific) in merge order
- **Memory**: ~50 resources per dictionary (typical); total ~400 resources
- **Startup Time**: Theme initialization adds <100ms to app startup

## Version History

### v4.0.0 (Current - .NET 10)
- ConsolidatedTheme.xaml introduced as single source of truth
- Unified color palette across all systems (Material Design 3, MahApps, custom)
- Complete fallback system for missing resources
- 6-step synchronous theme initialization sequence
- ResourceValidator with 16 critical resource checks

### v3.0.0 (Previous)
- Separate theme dictionaries (no consolidation)
- Runtime color overrides without fallback
- Potential blank UI if theme initialization timing wrong

## References

- **XAML Resource Dictionaries**: https://learn.microsoft.com/en-us/dotnet/desktop/wpf/fundamentals/xaml-resources
- **Material Design 3 WPF**: https://github.com/MaterialDesignInXAML/MaterialDesignInXamlToolkit
- **MahApps.Metro**: https://mahapps.com/
- **DynamicResource vs StaticResource**: https://learn.microsoft.com/en-us/dotnet/desktop/wpf/systems/xaml-resources-define

## Support

For theme-related issues:
1. Check startup.log in %LOCALAPPDATA%\SwiftGrab\
2. Enable Debug category output for "ThemeInitializer" and "ResourceValidator"
3. Verify all merged dictionaries loaded (check merged dictionary count)
4. Test with fallback colors (manually set MainWindow.Background to verify rendering works)
