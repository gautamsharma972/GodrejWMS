import { useState } from "react";
import { ScrollView, Text, View } from "react-native";
import { colors, radius, spacing, typography, themed } from "../theme";
import { openPrivacyPolicy } from "../utils/privacy";
import { AppIcon } from "./ui/AppIcon";
import { Button } from "./ui/Button";

const COUNTRY = "United States"; // both supported outside companies

type Props = { company: string; onAllow: () => Promise<void>; onDecline: () => void };

/** Asks before any chat data goes to an outside AI company. Nothing is sent until "Allow and continue" is pressed. */
export function AiConsentView({ company, onAllow, onDecline }: Props) {
  const [saving, setSaving] = useState(false);
  const allow = async () => {
    setSaving(true);
    await onAllow();
  };

  return (
    <ScrollView contentContainerStyle={styles.page}>
      <View style={styles.content}>
        <View style={styles.icon}>
          <AppIcon name="shield-checkmark-outline" size={30} color={colors.primary} />
        </View>
        <Text style={styles.title} accessibilityRole="header">Allow Nexa to use {company}?</Text>
        <Text style={styles.text}>
          Ask Nexa works with AI from {company}, an outside company in the {COUNTRY}. When you ask something, we send {company}:
        </Text>
        <View style={styles.list}>
          <Item icon="chatbubble-ellipses-outline" text="Your question and this chat" />
          <Item icon="camera-outline" text="Any photo you attach" />
          <Item icon="cube-outline" text="The warehouse data needed to answer, which can include people's names and their work records" />
        </View>
        <Text style={styles.text}>
          {company} processes this for us to prepare your answer. We do not sell it or use it to train AI.
        </Text>
        <Text style={styles.text}>You can change your mind at any time on the Account screen. The rest of the app works without Nexa.</Text>

        <Button title="Allow and continue" onPress={() => void allow()} loading={saving} style={styles.first} />
        <Button title="Don't allow" variant="outline" onPress={onDecline} disabled={saving} style={styles.second} />
        <Button title="Read the privacy policy" variant="ghost" onPress={openPrivacyPolicy} />
      </View>
    </ScrollView>
  );
}

function Item({ icon, text }: { icon: "chatbubble-ellipses-outline" | "camera-outline" | "cube-outline"; text: string }) {
  return (
    <View style={styles.item}>
      <AppIcon name={icon} size={20} color={colors.primaryLink} />
      <Text style={styles.itemText}>{text}</Text>
    </View>
  );
}

const styles = themed(() => ({
  page: { flexGrow: 1, padding: spacing.lg, paddingBottom: spacing.xxl },
  content: { width: "100%", maxWidth: 560, alignSelf: "center" },
  icon: {
    width: 60,
    height: 60,
    borderRadius: radius.pill,
    backgroundColor: colors.primarySoft,
    alignItems: "center",
    justifyContent: "center",
    marginTop: spacing.md,
    marginBottom: spacing.lg,
  },
  title: { ...typography.title, fontSize: 22, color: colors.textPrimary, marginBottom: spacing.md },
  text: { ...typography.body, color: colors.textSecondary, marginBottom: spacing.md },
  list: { backgroundColor: colors.surface, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border, padding: spacing.lg, gap: spacing.md, marginBottom: spacing.lg },
  item: { flexDirection: "row", alignItems: "flex-start", gap: spacing.md },
  itemText: { ...typography.body, color: colors.textPrimary, flex: 1 },
  first: { marginTop: spacing.md },
  second: { marginTop: spacing.sm, marginBottom: spacing.sm },
}));
