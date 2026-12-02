---
name: astryx-maui-design
description: Lumikeep's design system - Astryx (meta/astryx, MIT) Neutral theme tokens ported to .NET MAUI resources. Use when building or changing any Lumikeep page, control, color, spacing, radius or typography.
---
# Astryx -> MAUI design rules

Astryx is a React design system; Lumikeep ports its **token model**, not its code. Tokens live in `src/Lumikeep.App/Resources/Styles/Colors.xaml` and `Styles.xaml` (code access: `Theme/Tokens.cs`) and use `AppThemeBinding` for light/dark, mirroring Astryx's `[light, dark]` token pairs.

- **Colors:** use semantic keys (`BackgroundBody`, `BackgroundSurface`, `BackgroundCard`, `BackgroundMuted`, `TextPrimary`, `TextSecondary`, `Border`, `Accent`, `OnAccent`, `Success`, `Error`, `Info`). No raw hex in pages. The brand colors (`Brand`, `BrandAlt`) are Lumikeep's own and are used only for primary actions and the AI.
- **Radii:** `RadiusInner` 6, `RadiusElement` 10, `RadiusContainer` 12, `RadiusPage` 28, `RadiusChat` 28 (Astryx Neutral values).
- **Spacing:** 4-pt grid.
- **Motion:** fast 125 ms, medium 300 ms.
- **Type:** Astryx base 14 / ratio 1.2 on desktop, base 16 on touch. Figtree is OFL (not MIT/Apache), so Lumikeep uses Open Sans (Apache-2.0).
- **Icons:** Astryx Neutral uses Lucide (ISC license). Lumikeep draws its own path icons in `Theme/Tokens.cs` (`Icons`); do not import Lucide.
- Every interactive control sets `SemanticProperties.Description` (and `AutomationProperties.Name`) so screen readers, uiautomator and UI Automation can find it. Icon buttons must be real Buttons (`IconButton` wraps one), never tap-gesture Borders.
