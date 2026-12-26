import 'package:flutter/material.dart';

/// هوية الالتطبيقات - نفس ألوان لوحة الإدارة والكاشير (طوبي دافئ على خلفية كريمية).
class AppColors {
  static const accent = Color(0xFFB14A22);
  static const accentSoft = Color(0xFFFBEAE2);
  static const background = Color(0xFFFAF7F2);
  static const surface = Colors.white;
  static const surface2 = Color(0xFFF3EEE6);
  static const line = Color(0xFFE6DFD4);
  static const ink = Color(0xFF2B211B);
  static const ink2 = Color(0xFF6B6355);
  static const green = Color(0xFF15803D);
  static const greenSoft = Color(0xFFE5F4EA);
  static const red = Color(0xFFB3261E);
  static const redSoft = Color(0xFFFCE9E7);
  static const blue = Color(0xFF1D5FA8);
  static const blueSoft = Color(0xFFE6EFFA);
  static const amber = Color(0xFF8A5A00);
  static const amberSoft = Color(0xFFFFF1D6);
}

ThemeData buildAppTheme() {
  final scheme = ColorScheme.fromSeed(seedColor: AppColors.accent).copyWith(
    primary: AppColors.accent,
    onPrimary: Colors.white,
    primaryContainer: AppColors.accentSoft,
    onPrimaryContainer: AppColors.accent,
    surface: AppColors.surface,
    onSurface: AppColors.ink,
    onSurfaceVariant: AppColors.ink2,
    outline: AppColors.line,
    outlineVariant: AppColors.line,
    error: AppColors.red,
  );
  final base = ThemeData(colorScheme: scheme, useMaterial3: true, fontFamily: 'packages/spkt_core/NotoSansArabic');
  final shape = RoundedRectangleBorder(borderRadius: BorderRadius.circular(14));
  const buttonText = TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', fontSize: 16, fontWeight: FontWeight.w700);

  OutlineInputBorder border(Color color, [double width = 1]) =>
      OutlineInputBorder(borderRadius: BorderRadius.circular(14), borderSide: BorderSide(color: color, width: width));

  return base.copyWith(
    scaffoldBackgroundColor: AppColors.background,
    textTheme: base.textTheme.apply(bodyColor: AppColors.ink, displayColor: AppColors.ink),
    appBarTheme: const AppBarTheme(
      backgroundColor: AppColors.background,
      surfaceTintColor: Colors.transparent,
      foregroundColor: AppColors.ink,
      centerTitle: false,
      titleTextStyle: TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', fontSize: 20, fontWeight: FontWeight.w700, color: AppColors.ink),
    ),
    cardTheme: base.cardTheme.copyWith(
      color: AppColors.surface,
      surfaceTintColor: Colors.transparent,
      elevation: 0,
      margin: EdgeInsets.zero,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(16), side: const BorderSide(color: AppColors.line)),
    ),
    filledButtonTheme: FilledButtonThemeData(
      style: FilledButton.styleFrom(minimumSize: const Size(64, 52), shape: shape, textStyle: buttonText),
    ),
    outlinedButtonTheme: OutlinedButtonThemeData(
      style: OutlinedButton.styleFrom(
        minimumSize: const Size(64, 52),
        shape: shape,
        textStyle: buttonText,
        foregroundColor: AppColors.accent,
        side: const BorderSide(color: AppColors.line),
        backgroundColor: AppColors.surface,
      ),
    ),
    inputDecorationTheme: InputDecorationTheme(
      filled: true,
      fillColor: AppColors.surface,
      contentPadding: const EdgeInsets.symmetric(horizontal: 16, vertical: 16),
      hintStyle: const TextStyle(color: AppColors.ink2),
      border: border(AppColors.line),
      enabledBorder: border(AppColors.line),
      focusedBorder: border(AppColors.accent, 1.6),
      errorBorder: border(AppColors.red),
      focusedErrorBorder: border(AppColors.red, 1.6),
    ),
    chipTheme: base.chipTheme.copyWith(
      backgroundColor: AppColors.surface,
      selectedColor: AppColors.accent,
      showCheckmark: false,
      side: const BorderSide(color: AppColors.line),
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
    ),
    navigationBarTheme: NavigationBarThemeData(
      backgroundColor: AppColors.surface,
      surfaceTintColor: Colors.transparent,
      indicatorColor: AppColors.accentSoft,
      height: 68,
      iconTheme: WidgetStateProperty.resolveWith(
          (s) => IconThemeData(color: s.contains(WidgetState.selected) ? AppColors.accent : AppColors.ink2)),
      labelTextStyle: WidgetStateProperty.resolveWith((s) => TextStyle(
            fontFamily: 'packages/spkt_core/NotoSansArabic',
            fontSize: 12,
            fontWeight: s.contains(WidgetState.selected) ? FontWeight.w700 : FontWeight.w400,
            color: s.contains(WidgetState.selected) ? AppColors.accent : AppColors.ink2,
          )),
    ),
    snackBarTheme: SnackBarThemeData(
      behavior: SnackBarBehavior.floating,
      backgroundColor: AppColors.ink,
      contentTextStyle: const TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', color: Colors.white, fontSize: 14),
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(12)),
    ),
    dialogTheme: DialogThemeData(
      backgroundColor: AppColors.surface,
      surfaceTintColor: Colors.transparent,
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(20)),
      titleTextStyle: const TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', fontSize: 19, fontWeight: FontWeight.w700, color: AppColors.ink),
      contentTextStyle: const TextStyle(fontFamily: 'packages/spkt_core/NotoSansArabic', fontSize: 14.5, height: 1.6, color: AppColors.ink2),
    ),
    dividerTheme: const DividerThemeData(color: AppColors.line, space: 1, thickness: 1),
    progressIndicatorTheme: const ProgressIndicatorThemeData(color: AppColors.accent),
  );
}
