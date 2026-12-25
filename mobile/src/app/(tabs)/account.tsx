import Constants from "expo-constants";
import { useFocusEffect, useLocalSearchParams, useRouter } from "expo-router";
import { useCallback } from "react";
import { Alert, ScrollView, Text, TouchableOpacity, View } from "react-native";
import { useAuth } from "../../auth/AuthContext";
import { useAiConsent } from "../../chat/aiConsent";
import { AppIcon } from "../../components/ui/AppIcon";
import { Button } from "../../components/ui/Button";
import { Card } from "../../components/ui/Card";
import { Screen } from "../../components/ui/Screen";
import { colors, radius, spacing, typography, themed } from "../../theme";
import { useTheme, type ThemeMode } from "../../theme/ThemeContext";
import { lightTap } from "../../utils/haptics";
import { openPrivacyPolicy } from "../../utils/privacy";

const THEME_OPTIONS: { value: ThemeMode; label: string; icon: "sunny-outline" | "moon-outline" | "phone-portrait-outline" }[] = [
  { value: "light", label: "Light", icon: "sunny-outline" },
  { value: "dark", label: "Dark", icon: "moon-outline" },
  { value: "system", label: "System", icon: "phone-portrait-outline" },
];

export default function AccountScreen() {
  const { token, user, permissions, logout } = useAuth();
  const canChat = permissions.includes("Ai.Chat");
  const ai = useAiConsent(token, user?.userId, canChat);
  // The answer may have been given on the Nexa screen since this tab was last shown.
  const { refresh: refreshAi } = ai;
  useFocusEffect(useCallback(() => refreshAi(), [refreshAi]));
  const { mode, setMode } = useTheme();
  const router = useRouter();
  const { back } = useLocalSearchParams<{ back?: string }>();

  const initials = (user?.fullName ?? "?")
    .split(" ")
    .filter(Boolean)
    .slice(0, 2)
    .map((part) => part[0]?.toUpperCase())
    .join("");

  const appVersion = Constants.expoConfig?.version;

  return (
    <Screen edges={["top", "bottom"]}>
      <ScrollView contentContainerStyle={styles.scrollContent} showsVerticalScrollIndicator={false} keyboardShouldPersistTaps="handled">
      <View style={styles.headerRow}>
        {back ? (
          <TouchableOpacity
            style={styles.backButton}
            activeOpacity={0.72}
            accessibilityRole="button"
            accessibilityLabel="Go back"
            hitSlop={8}
            onPress={() => {
              lightTap();
              // Pop back to where the user came from; pushing it would stack a second copy and break Android/iOS back.
              if (router.canGoBack()) router.back();
              else router.replace(back as never);
            }}
          >
            <AppIcon name="arrow-back" size={20} color={colors.textPrimary} />
          </TouchableOpacity>
        ) : null}
        <Text style={styles.heading}>Account</Text>
      </View>

      <Card style={styles.profileCard}>
        <View style={styles.avatar}>
          <Text style={styles.avatarText}>{initials}</Text>
        </View>
        <Text style={styles.name}>{user?.fullName ?? "Unknown"}</Text>
        <View style={styles.roleRow}>
          {(user?.roles ?? []).map((role) => (
            <View key={role} style={styles.rolePill}>
              <Text style={styles.rolePillText}>{role}</Text>
            </View>
          ))}
        </View>
      </Card>

      <Card style={styles.infoCard}>
        <Text style={styles.sectionLabel}>Appearance</Text>
        <View style={styles.themeRow}>
          {THEME_OPTIONS.map((o) => {
            const on = o.value === mode;
            return (
              <TouchableOpacity
                key={o.value}
                style={[styles.themeOption, on && styles.themeOptionOn]}
                activeOpacity={0.8}
                onPress={() => { lightTap(); setMode(o.value); }}
                accessibilityRole="radio"
                accessibilityState={{ selected: on }}
                accessibilityLabel={`${o.label} theme`}
              >
                <AppIcon name={o.icon} size={20} color={on ? colors.textOnPrimary : colors.textSecondary} />
                <Text style={[styles.themeText, on && styles.themeTextOn]}>{o.label}</Text>
              </TouchableOpacity>
            );
          })}
        </View>
        <Text style={styles.themeHint}>{mode === "system" ? "Follows your phone's light or dark setting." : mode === "dark" ? "Easier on the eyes in low light." : "Bright and clear in daylight."}</Text>
      </Card>

      {canChat && ai.company && (ai.status === "allowed" || ai.status === "ask") ? (
        <Card style={styles.infoCard}>
          <Text style={styles.sectionLabel}>Ask Nexa and your data</Text>
          <Text style={styles.aiText}>
            {ai.status === "allowed"
              ? `You allowed Nexa to send your questions, photos and the data needed to answer to ${ai.company}.`
              : `Nexa may not send anything to ${ai.company}. It will ask you when you open it.`}
          </Text>
          {ai.status === "allowed" ? (
            <Button
              title="Withdraw permission"
              variant="outline"
              style={styles.aiButton}
              onPress={() =>
                Alert.alert("Withdraw permission?", "Ask Nexa stops working for you until you allow it again. The rest of the app is not affected.", [
                  { text: "Cancel", style: "cancel" },
                  {
                    text: "Withdraw",
                    style: "destructive",
                    onPress: () => ai.withdraw().catch(() => Alert.alert("Could not withdraw", "Nothing was changed. Please try again.")),
                  },
                ])
              }
            />
          ) : null}
        </Card>
      ) : null}

      <Card style={styles.infoCard}>
        <TouchableOpacity style={styles.linkRow} activeOpacity={0.72} accessibilityRole="link" onPress={openPrivacyPolicy}>
          <Text style={styles.infoLabel}>Privacy policy</Text>
          <AppIcon name="open-outline" size={18} color={colors.primaryLink} />
        </TouchableOpacity>
      </Card>

      {appVersion && (
        <Card style={styles.infoCard}>
          <View style={styles.infoRow}>
            <Text style={styles.infoLabel}>App version</Text>
            <Text style={styles.infoValue}>{appVersion}</Text>
          </View>
        </Card>
      )}

      <Button
        title="Sign out"
        variant="danger"
        onPress={() =>
          Alert.alert("Sign out?", "You will need to sign in again to continue.", [
            { text: "Cancel", style: "cancel" },
            { text: "Sign out", style: "destructive", onPress: () => logout() },
          ])
        }
        style={styles.signOut}
      />

      <Text style={styles.copyright}>© {new Date().getFullYear()} Nexspire Tech</Text>
      </ScrollView>
    </Screen>
  );
}

const styles = themed(() => ({
  scrollContent: { padding: 16, paddingBottom: 32 },
  headerRow: { flexDirection: "row", alignItems: "center", marginBottom: spacing.lg },
  backButton: {
    width: 34,
    height: 34,
    borderRadius: radius.pill,
    backgroundColor: colors.neutralSoft,
    alignItems: "center",
    justifyContent: "center",
    marginRight: spacing.sm,
  },
  heading: { ...typography.display, fontSize: 24, color: colors.textPrimary },
  profileCard: { alignItems: "center", paddingVertical: spacing.xxl },
  avatar: {
    width: 76,
    height: 76,
    borderRadius: radius.pill,
    backgroundColor: colors.primary,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: spacing.md,
  },
  avatarText: { color: colors.textOnPrimary, fontWeight: "800", fontSize: 26 },
  name: { ...typography.title, color: colors.textPrimary },
  roleRow: { flexDirection: "row", flexWrap: "wrap", justifyContent: "center", gap: spacing.sm, marginTop: spacing.md },
  rolePill: { backgroundColor: colors.primarySoft, borderRadius: radius.pill, paddingHorizontal: spacing.md, paddingVertical: 5 },
  rolePillText: { color: colors.primaryText, fontWeight: "700", fontSize: 12 },
  infoCard: { marginTop: spacing.lg },
  sectionLabel: { ...typography.label, color: colors.textMuted, textTransform: "uppercase", letterSpacing: 0.6, marginBottom: spacing.md },
  themeRow: { flexDirection: "row", backgroundColor: colors.surfaceAlt, borderRadius: radius.md, padding: 3 },
  themeOption: { flex: 1, alignItems: "center", gap: 4, paddingVertical: spacing.md, borderRadius: radius.md - 3 },
  themeOptionOn: { backgroundColor: colors.primary },
  themeText: { ...typography.label, color: colors.textSecondary },
  themeTextOn: { color: colors.textOnPrimary },
  themeHint: { ...typography.caption, color: colors.textMuted, marginTop: spacing.sm },
  aiText: { ...typography.body, color: colors.textSecondary },
  aiButton: { marginTop: spacing.md },
  linkRow: { flexDirection: "row", justifyContent: "space-between", alignItems: "center" },
  infoRow: { flexDirection: "row", justifyContent: "space-between" },
  infoLabel: { ...typography.body, color: colors.textSecondary },
  infoValue: { ...typography.bodyStrong, color: colors.textPrimary },
  signOut: { marginTop: spacing.xxl },
  copyright: { ...typography.caption, color: colors.textMuted, textAlign: "center", marginTop: spacing.xl, opacity: 0.8 },
}));
