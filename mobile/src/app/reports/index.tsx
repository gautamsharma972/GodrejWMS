import { useRouter } from "expo-router";
import { ScrollView, StyleSheet, Text, TouchableOpacity, View } from "react-native";
import { useAuth } from "../../auth/AuthContext";
import { AppIcon } from "../../components/ui/AppIcon";
import { Screen } from "../../components/ui/Screen";
import { colors, radius, shadow, spacing, typography } from "../../theme";
import { lightTap } from "../../utils/haptics";
import { REPORTS, REPORT_GROUPS } from "../../reports/definitions";

/** The reports hub: every report grouped the way the web Reports menu is. Which reports appear is decided by the same permission the
 * web uses for the menu (Menu.ViewReports) - the server enforces it again on every request. */
export default function ReportsHubScreen() {
  const router = useRouter();
  const { permissions } = useAuth();
  const canView = permissions.includes("Menu.ViewReports");

  return (
    <Screen>
      <ScrollView contentContainerStyle={styles.page}>
        {!canView ? <Text style={styles.empty}>You do not have access to reports.</Text> : null}
        {canView
          ? REPORT_GROUPS.map((group) => {
              const items = REPORTS.filter((r) => r.group === group);
              if (items.length === 0) return null;
              return (
                <View key={group} style={styles.group}>
                  <Text style={styles.groupTitle}>{group}</Text>
                  {items.map((report) => (
                    <TouchableOpacity
                      key={report.key}
                      style={styles.row}
                      activeOpacity={0.75}
                      onPress={() => {
                        lightTap();
                        router.push({ pathname: "/reports/[key]", params: { key: report.key } });
                      }}
                    >
                      <View style={styles.iconWrap}>
                        <AppIcon name={report.icon} size={20} color={colors.primary} />
                      </View>
                      <View style={styles.copy}>
                        <Text style={styles.title}>{report.title}</Text>
                        <Text style={styles.subtitle}>{report.subtitle}</Text>
                      </View>
                      <AppIcon name="chevron-forward" size={18} color={colors.textMuted} />
                    </TouchableOpacity>
                  ))}
                </View>
              );
            })
          : null}
      </ScrollView>
    </Screen>
  );
}

const styles = StyleSheet.create({
  page: { padding: spacing.lg, paddingBottom: spacing.xxxl },
  group: { marginBottom: spacing.xl },
  groupTitle: { ...typography.label, color: colors.textSecondary, textTransform: "uppercase", letterSpacing: 0.6, marginBottom: spacing.sm },
  row: {
    flexDirection: "row",
    alignItems: "center",
    backgroundColor: colors.surface,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    padding: spacing.md,
    marginBottom: spacing.sm,
    ...shadow.card,
  },
  iconWrap: {
    width: 40,
    height: 40,
    borderRadius: 12,
    backgroundColor: colors.primarySoft,
    alignItems: "center",
    justifyContent: "center",
    marginRight: spacing.md,
  },
  copy: { flex: 1 },
  title: { ...typography.subtitle, color: colors.textPrimary },
  subtitle: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  empty: { ...typography.body, color: colors.textSecondary, textAlign: "center", marginTop: spacing.xxxl },
});
