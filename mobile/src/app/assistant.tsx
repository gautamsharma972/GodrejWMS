import { Stack } from "expo-router";
import { useEffect, useRef, useState } from "react";
import { Animated, KeyboardAvoidingView, Platform, ScrollView, Share, Text, TextInput, TouchableOpacity, View } from "react-native";
import { downloadAssistantFile } from "../api/endpoints";
import { ApiError } from "../api/client";
import { useAuth } from "../auth/AuthContext";
import { addNotice, clearChat, loadChat, retry, sendMessage, useChat, type Turn } from "../chat/assistantStore";
import { AppIcon } from "../components/ui/AppIcon";
import { BarRow } from "../components/ui/BarRow";
import { FadeInUp } from "../components/ui/FadeInUp";
import { HeaderAccountButton } from "../components/ui/HeaderAccountButton";
import { PieChart } from "../components/ui/PieChart";
import { RichText } from "../components/ui/RichText";
import { Screen } from "../components/ui/Screen";
import type { ChatAttachmentDto } from "../types/api";
import { colors, radius, shadow, spacing, typography, themed } from "../theme";
import { lightTap, successPulse } from "../utils/haptics";
import { saveAndShareFile } from "../utils/saveAndShare";

/** Speech-to-text is a native module: a build made before it was added does not contain it, so it is loaded defensively and the microphone only
 * appears when it is really there (the phone keyboard's own dictation always works as well). */
type SpeechModule = typeof import("expo-speech-recognition");
let Speech: SpeechModule | null = null;
try {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  Speech = require("expo-speech-recognition") as SpeechModule;
} catch {
  Speech = null;
}
// Always the same function between renders (module scope), so the hook order never changes.
const useSpeechEvent: SpeechModule["useSpeechRecognitionEvent"] = Speech?.useSpeechRecognitionEvent ?? ((() => undefined) as never);

/** Languages offered for speaking: the phone's engine decides which are actually available. */
const VOICE_LANGUAGES = [
  { label: "EN", code: "en-IN" },
  { label: "हिं", code: "hi-IN" },
  { label: "मरा", code: "mr-IN" },
];

/** Table rows previewed on a phone; the download has everything. */
const PREVIEW_ROWS = 6;
const EXPANDED_ROWS = 30;

/** Starter questions that fit what this user's role can actually reach, so the first tap always works. */
function suggestionsFor(permissions: string[]): string[] {
  const has = (key: string) => permissions.includes(key);
  const list: string[] = [];
  if (has("Menu.ViewReports")) {
    list.push("How many boxes are in stock, by warehouse?", "Show slow-moving stock older than 90 days as a chart");
  }
  if (has("Menu.ViewDashboard")) list.push("Show stock ageing by brand");
  if (has("Menu.ViewInwardNoPkm") || has("Inward.Confirm")) list.push("Which inward putaways are open?");
  if (has("Pullout.Confirm") || has("Pullout.View")) list.push("Which pullouts are waiting for confirmation?");
  if (has("Reports.Export")) list.push("Export today's pending pullouts to Excel");
  return list.slice(0, 5);
}

/** Chat for every role. The server decides what each person may reach (and says so plainly when a question is outside
 * their role); the assistant can show tables, charts and downloads; it never saves data from the phone. */
export default function AssistantScreen() {
  const { token, user, permissions } = useAuth();
  const { turns, busy, loaded } = useChat();
  const [draft, setDraft] = useState("");
  const scroller = useRef<ScrollView>(null);
  const [showJump, setShowJump] = useState(false);
  const atBottom = useRef(true);

  // The conversation lives in the store (saved on the phone), so it is still here after leaving the screen or restarting the app.
  useEffect(() => {
    if (user?.userId) void loadChat(user.userId);
  }, [user?.userId]);

  const [listening, setListening] = useState(false);
  const [voiceLang, setVoiceLang] = useState(0);
  const [voiceNote, setVoiceNote] = useState<string | null>(null);
  useSpeechEvent("start", () => setListening(true));
  useSpeechEvent("end", () => setListening(false));
  useSpeechEvent("result", (e) => {
    const text = e.results?.[0]?.transcript;
    if (text) setDraft(text);
  });
  useSpeechEvent("error", (e) => {
    setListening(false);
    setVoiceNote(e.error === "not-allowed" ? "Allow the microphone and speech recognition in Settings to speak." : "Could not hear that. Try again.");
  });

  const toggleMic = async () => {
    if (!Speech) return;
    setVoiceNote(null);
    if (listening) {
      Speech.ExpoSpeechRecognitionModule.stop();
      return;
    }
    const permission = await Speech.ExpoSpeechRecognitionModule.requestPermissionsAsync();
    if (!permission.granted) {
      setVoiceNote("Allow the microphone and speech recognition in Settings to speak.");
      return;
    }
    Speech.ExpoSpeechRecognitionModule.start({ lang: VOICE_LANGUAGES[voiceLang].code, interimResults: true, continuous: false });
  };
  const suggestions = suggestionsFor(permissions);

  const send = (text: string) => {
    if (!token || !text.trim() || busy) return;
    lightTap();
    setDraft("");
    atBottom.current = true;
    void sendMessage(token, text).then(() => successPulse());
  };

  const saveFile = async (a: ChatAttachmentDto) => {
    if (!token || !a.downloadId) return;
    try {
      const file = await downloadAssistantFile(token, a.downloadId);
      const mime = file.fileName.toLowerCase().endsWith(".csv") ? "text/csv" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
      await saveAndShareFile(file.bytes, a.fileName ?? file.fileName, mime);
    } catch (e) {
      addNotice(e instanceof ApiError ? e.message : "Could not download the file. It may have expired - ask me to create it again.");
    }
  };

  const newChat = () => {
    if (turns.length === 0) return;
    lightTap();
    void clearChat();
  };

  const lastIndex = turns.length - 1;
  return (
    <Screen>
      <Stack.Screen
        options={{
          headerRight: () => (
            <View style={styles.headerActions}>
              {turns.length > 0 ? (
                <TouchableOpacity onPress={newChat} hitSlop={8} accessibilityRole="button" accessibilityLabel="Start a new chat" style={styles.headerBtn}>
                  <AppIcon name="create-outline" size={20} color={colors.textOnDarkPrimary} />
                </TouchableOpacity>
              ) : null}
              <HeaderAccountButton />
            </View>
          ),
        }}
      />
      <KeyboardAvoidingView style={styles.flex} behavior={Platform.OS === "ios" ? "padding" : undefined} keyboardVerticalOffset={90}>
        <ScrollView
          ref={scroller}
          contentContainerStyle={styles.page}
          keyboardShouldPersistTaps="handled"
          keyboardDismissMode="interactive"
          scrollEventThrottle={64}
          onScroll={(e) => {
            const { contentOffset, contentSize, layoutMeasurement } = e.nativeEvent;
            const near = contentSize.height - (contentOffset.y + layoutMeasurement.height) < 160;
            atBottom.current = near;
            setShowJump((v) => (v === !near ? v : !near));
          }}
          onContentSizeChange={() => {
            // New content follows the conversation, unless the reader scrolled up to look at something.
            if (atBottom.current) scroller.current?.scrollToEnd({ animated: true });
          }}
        >
          {!loaded ? null : turns.length === 0 ? (
            <FadeInUp style={styles.intro}>
              <View style={styles.introIcon}>
                <AppIcon name="sparkles" size={28} color={colors.primary} />
              </View>
              <Text style={styles.introTitle}>Ask about your warehouse</Text>
              <Text style={styles.introText}>Ask in English, हिन्दी, मराठी or Hinglish. I show tables and charts, make Excel files and draft notes - only from what your role allows.</Text>
              {suggestions.map((s, i) => (
                <FadeInUp key={s} delay={80 * (i + 1)} style={styles.suggestionWrap}>
                  <TouchableOpacity style={styles.suggestion} activeOpacity={0.75} onPress={() => send(s)}>
                    <AppIcon name="arrow-forward-circle-outline" size={18} color={colors.primaryLink} />
                    <Text style={styles.suggestionText}>{s}</Text>
                  </TouchableOpacity>
                </FadeInUp>
              ))}
            </FadeInUp>
          ) : null}

          {turns.map((t, i) =>
            t.role === "user" ? (
              <View key={t.id} style={styles.bubbleUser}>
                <Text style={styles.bubbleUserText} selectable>
                  {t.text}
                </Text>
              </View>
            ) : (
              <AnswerCard
                key={t.id}
                turn={t}
                isLast={i === lastIndex}
                onDownload={saveFile}
                onRetry={() => token && retry(token, t.id, false)}
                onRefresh={() => token && retry(token, t.id, true)}
              />
            ),
          )}
          {!busy && lastIndex >= 0 && turns[lastIndex].suggestions?.length ? (
            <View style={styles.nextRow}>
              {turns[lastIndex].suggestions!.map((q) => (
                <TouchableOpacity key={q} style={styles.nextChip} activeOpacity={0.75} onPress={() => send(q)}>
                  <Text style={styles.nextText}>{q}</Text>
                </TouchableOpacity>
              ))}
            </View>
          ) : null}
        </ScrollView>

        {showJump ? (
          <TouchableOpacity style={styles.jump} onPress={() => scroller.current?.scrollToEnd({ animated: true })} accessibilityLabel="Jump to latest message">
            <AppIcon name="arrow-down" size={18} color={colors.primary} />
          </TouchableOpacity>
        ) : null}

        {voiceNote ? <Text style={styles.voiceNote}>{voiceNote}</Text> : null}
        <View style={styles.inputBar}>
          {Speech ? (
            <>
              <TouchableOpacity
                style={[styles.mic, listening && styles.micOn]}
                onPress={toggleMic}
                accessibilityRole="button"
                accessibilityLabel={listening ? "Stop listening" : "Speak your question"}
              >
                <AppIcon name={listening ? "stop" : "mic-outline"} size={20} color={listening ? colors.textOnPrimary : colors.primary} />
              </TouchableOpacity>
              <TouchableOpacity style={styles.lang} onPress={() => setVoiceLang((i) => (i + 1) % VOICE_LANGUAGES.length)} accessibilityLabel="Change spoken language">
                <Text style={styles.langText}>{VOICE_LANGUAGES[voiceLang].label}</Text>
              </TouchableOpacity>
            </>
          ) : null}
          <TextInput
            style={styles.input}
            value={draft}
            onChangeText={setDraft}
            placeholder={listening ? "Listening…" : "Ask Nexa…"}
            placeholderTextColor={colors.textMuted}
            multiline
            blurOnSubmit
            returnKeyType="send"
            onSubmitEditing={() => send(draft)}
            maxLength={2000}
          />
          <TouchableOpacity
            style={[styles.send, (!draft.trim() || busy) && styles.sendDisabled]}
            disabled={!draft.trim() || busy}
            onPress={() => send(draft)}
            accessibilityRole="button"
            accessibilityLabel="Send question"
          >
            <AppIcon name="arrow-up" size={20} color={colors.textOnPrimary} />
          </TouchableOpacity>
        </View>
      </KeyboardAvoidingView>
    </Screen>
  );
}

/** Three dots that breathe, with a status line that changes so a slow answer never looks stuck. */
function Thinking() {
  const [phase, setPhase] = useState(0);
  const [dots] = useState(() => [0, 1, 2].map(() => new Animated.Value(0.3)));
  useEffect(() => {
    const loops = dots.map((d, i) =>
      Animated.loop(
        Animated.sequence([
          Animated.delay(i * 160),
          Animated.timing(d, { toValue: 1, duration: 380, useNativeDriver: true }),
          Animated.timing(d, { toValue: 0.3, duration: 380, useNativeDriver: true }),
        ]),
      ),
    );
    loops.forEach((l) => l.start());
    const timer = setInterval(() => setPhase((p) => p + 1), 3500);
    return () => {
      loops.forEach((l) => l.stop());
      clearInterval(timer);
    };
  }, [dots]);
  const messages = ["Looking at your data…", "Checking what your role can see…", "Putting the answer together…", "Almost there…"];
  return (
    <View style={styles.thinking}>
      <View style={styles.dots}>
        {dots.map((d, i) => (
          <Animated.View key={i} style={[styles.dot, { opacity: d }]} />
        ))}
      </View>
      <Text style={styles.thinkingText}>{messages[Math.min(phase, messages.length - 1)]}</Text>
    </View>
  );
}

function AnswerCard({
  turn,
  isLast,
  onDownload,
  onRetry,
  onRefresh,
}: {
  turn: Turn;
  isLast: boolean;
  onDownload: (a: ChatAttachmentDto) => void;
  onRetry: () => void;
  onRefresh: () => void;
}) {
  return (
    <View style={styles.answerRow}>
      <View style={styles.avatar}>
        <AppIcon name="sparkles" size={14} color={colors.textOnPrimary} />
      </View>
      <View style={[styles.card, turn.isError && styles.cardWarn]}>
        {turn.pending ? (
          <Thinking />
        ) : (
          <>
            <RichText text={turn.text} color={turn.isError ? colors.warningText : undefined} />
            {turn.attachments.map((a, i) => (
              <Attachment key={i} a={a} onDownload={() => onDownload(a)} />
            ))}
            {turn.savedMinutes != null ? (
              <View style={styles.savedRow}>
                <AppIcon name="flash-outline" size={14} color={colors.textMuted} />
                <Text style={styles.savedText}>Saved answer · {turn.savedMinutes} min ago</Text>
                {isLast ? (
                  <TouchableOpacity onPress={onRefresh} hitSlop={8} accessibilityRole="button" accessibilityLabel="Check again for the latest">
                    <Text style={styles.savedAction}>Refresh</Text>
                  </TouchableOpacity>
                ) : null}
              </View>
            ) : null}
            {turn.isError && turn.question && isLast ? (
              <TouchableOpacity style={styles.retry} onPress={onRetry} accessibilityRole="button">
                <AppIcon name="refresh" size={16} color={colors.warningText} />
                <Text style={styles.retryText}>Try again</Text>
              </TouchableOpacity>
            ) : null}
            {!turn.isError && turn.text ? (
              <TouchableOpacity
                style={styles.shareBtn}
                onPress={() => {
                  lightTap();
                  void Share.share({ message: turn.text });
                }}
                hitSlop={8}
                accessibilityRole="button"
                accessibilityLabel="Share this answer"
              >
                <AppIcon name="share-outline" size={16} color={colors.textMuted} />
              </TouchableOpacity>
            ) : null}
          </>
        )}
      </View>
    </View>
  );
}

function Attachment({ a, onDownload }: { a: ChatAttachmentDto; onDownload: () => void }) {
  const [expanded, setExpanded] = useState(false);
  if (a.type === "table" && a.rows && a.columns) {
    const rows = a.rows.slice(0, expanded ? EXPANDED_ROWS : PREVIEW_ROWS);
    return (
      <View style={styles.attachment}>
        <Text style={styles.attachTitle}>{a.title}</Text>
        {rows.map((row, i) => (
          <View key={i} style={styles.row}>
            {a.columns!.slice(0, 5).map((col, ci) =>
              row[ci] ? (
                <View key={col} style={styles.cell}>
                  <Text style={styles.cellLabel}>{col}</Text>
                  <Text style={styles.cellValue} numberOfLines={2}>
                    {row[ci]}
                  </Text>
                </View>
              ) : null,
            )}
          </View>
        ))}
        <View style={styles.tableFooter}>
          <Text style={styles.footer}>
            Showing {rows.length} of {a.totalCount} row(s){a.totalCount > rows.length && (expanded || a.rows.length <= PREVIEW_ROWS) ? " · ask me to export for all" : ""}
          </Text>
          {a.rows.length > PREVIEW_ROWS ? (
            <TouchableOpacity onPress={() => setExpanded((v) => !v)} hitSlop={8} accessibilityRole="button">
              <Text style={styles.savedAction}>{expanded ? "Show less" : `Show ${Math.min(a.rows.length, EXPANDED_ROWS) - PREVIEW_ROWS} more`}</Text>
            </TouchableOpacity>
          ) : null}
        </View>
      </View>
    );
  }

  if (a.type === "bar" && a.points?.length) {
    const max = Math.max(...a.points.map((p) => p.value), 1);
    return (
      <View style={styles.attachment}>
        <Text style={styles.attachTitle}>{a.title}</Text>
        {a.points.map((p) => (
          <BarRow key={p.label} label={p.label} percent={(p.value / max) * 100} valueText={p.value.toLocaleString("en-IN", { maximumFractionDigits: 2 })} />
        ))}
      </View>
    );
  }

  if (a.type === "pie" && a.points?.length) {
    return (
      <View style={styles.attachment}>
        <Text style={styles.attachTitle}>{a.title}</Text>
        <PieChart slices={a.points.map((p) => ({ name: p.label, value: p.value }))} />
      </View>
    );
  }

  if (a.type === "download" && a.downloadId) {
    return (
      <TouchableOpacity style={styles.download} activeOpacity={0.8} onPress={onDownload} accessibilityRole="button">
        <AppIcon name="download-outline" size={18} color={colors.textOnPrimary} />
        <Text style={styles.downloadText}>{a.fileName ?? "Download"}</Text>
      </TouchableOpacity>
    );
  }

  return null;
}

const styles = themed(() => ({
  flex: { flex: 1 },
  page: { padding: spacing.lg, paddingBottom: spacing.xl, gap: spacing.md },
  intro: { alignItems: "center", paddingTop: spacing.xl },
  introIcon: {
    width: 56,
    height: 56,
    borderRadius: 28,
    backgroundColor: colors.primarySoft,
    alignItems: "center",
    justifyContent: "center",
    marginBottom: spacing.md,
  },
  introTitle: { ...typography.title, color: colors.textPrimary, textAlign: "center" },
  introText: { ...typography.body, color: colors.textSecondary, textAlign: "center", marginTop: spacing.sm, marginBottom: spacing.lg },
  suggestion: {
    flexDirection: "row",
    alignItems: "center",
    gap: spacing.sm,
    alignSelf: "stretch",
    backgroundColor: colors.surface,
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: radius.lg,
    padding: spacing.md,
    marginBottom: spacing.sm,
  },
  suggestionText: { ...typography.body, color: colors.primaryLink },
  bubbleUser: {
    alignSelf: "flex-end",
    maxWidth: "85%",
    backgroundColor: colors.primary,
    borderRadius: radius.lg,
    paddingVertical: spacing.sm,
    paddingHorizontal: spacing.md,
  },
  bubbleUserText: { ...typography.body, color: colors.textOnPrimary },
  headerActions: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  headerBtn: { width: 34, height: 34, borderRadius: 17, alignItems: "center", justifyContent: "center" },
  suggestionWrap: { alignSelf: "stretch" },
  answerRow: { flexDirection: "row", alignItems: "flex-start", gap: spacing.sm },
  avatar: { width: 26, height: 26, borderRadius: 13, backgroundColor: colors.primary, alignItems: "center", justifyContent: "center", marginTop: 2 },
  thinking: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  dots: { flexDirection: "row", gap: 5 },
  dot: { width: 8, height: 8, borderRadius: 4, backgroundColor: colors.primary },
  thinkingText: { ...typography.body, color: colors.textMuted },
  savedRow: { flexDirection: "row", alignItems: "center", gap: spacing.xs, marginTop: spacing.md },
  savedText: { ...typography.label, color: colors.textMuted, fontWeight: "500" },
  savedAction: { ...typography.label, color: colors.primaryLink, marginLeft: spacing.sm },
  retry: { flexDirection: "row", alignItems: "center", gap: spacing.xs, alignSelf: "flex-start", marginTop: spacing.md },
  retryText: { ...typography.subtitle, color: colors.warningText },
  shareBtn: { alignSelf: "flex-end", marginTop: spacing.sm },
  tableFooter: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", marginTop: spacing.md },
  jump: {
    position: "absolute",
    right: spacing.lg,
    bottom: 76,
    width: 38,
    height: 38,
    borderRadius: 19,
    backgroundColor: colors.surface,
    borderWidth: 1,
    borderColor: colors.border,
    alignItems: "center",
    justifyContent: "center",
    ...shadow.card,
  },
  card: {
    flex: 1,
    backgroundColor: colors.surface,
    borderRadius: radius.lg,
    borderWidth: 1,
    borderColor: colors.border,
    padding: spacing.md,
    ...shadow.card,
  },
  cardWarn: { backgroundColor: colors.warningSoft, borderColor: colors.warningSoft },
  warnText: { color: colors.warningText },
  answerText: { ...typography.body, color: colors.textPrimary },
  attachment: { marginTop: spacing.md, borderTopWidth: 1, borderTopColor: colors.border, paddingTop: spacing.sm },
  attachTitle: { ...typography.subtitle, color: colors.textPrimary, marginBottom: spacing.xs },
  row: {
    flexDirection: "row",
    flexWrap: "wrap",
    gap: spacing.md,
    borderTopWidth: 1,
    borderTopColor: colors.border,
    marginTop: spacing.sm,
    paddingTop: spacing.sm,
  },
  cell: { minWidth: 90 },
  cellLabel: { ...typography.label, color: colors.textMuted },
  cellValue: { ...typography.body, color: colors.textPrimary },
  footer: { ...typography.label, color: colors.textMuted, flex: 1 },
  download: {
    flexDirection: "row",
    alignItems: "center",
    alignSelf: "flex-start",
    gap: spacing.sm,
    backgroundColor: colors.primary,
    borderRadius: radius.pill,
    paddingVertical: spacing.sm,
    paddingHorizontal: spacing.lg,
    marginTop: spacing.md,
  },
  downloadText: { ...typography.subtitle, color: colors.textOnPrimary },
  mic: { width: 42, height: 42, borderRadius: 21, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.surface, alignItems: "center", justifyContent: "center" },
  micOn: { backgroundColor: colors.danger, borderColor: colors.danger },
  lang: { paddingHorizontal: spacing.sm, height: 42, alignItems: "center", justifyContent: "center" },
  langText: { ...typography.label, color: colors.primaryLink },
  voiceNote: { ...typography.label, color: colors.warningText, paddingHorizontal: spacing.lg, paddingTop: spacing.xs },
  nextRow: { flexDirection: "row", flexWrap: "wrap", gap: spacing.sm },
  nextChip: { borderWidth: 1, borderColor: colors.border, backgroundColor: colors.surface, borderRadius: radius.pill, paddingVertical: 6, paddingHorizontal: spacing.md },
  nextText: { ...typography.label, color: colors.primaryLink },
  inputBar: {
    flexDirection: "row",
    alignItems: "flex-end",
    gap: spacing.sm,
    padding: spacing.md,
    borderTopWidth: 1,
    borderTopColor: colors.border,
    backgroundColor: colors.surface,
  },
  input: {
    flex: 1,
    ...typography.body,
    color: colors.textPrimary,
    backgroundColor: colors.background,
    borderRadius: radius.pill,
    borderWidth: 1,
    borderColor: colors.border,
    paddingHorizontal: spacing.lg,
    paddingTop: 10,
    paddingBottom: 10,
    maxHeight: 120,
  },
  send: { width: 42, height: 42, borderRadius: 21, backgroundColor: colors.primary, alignItems: "center", justifyContent: "center" },
  sendDisabled: { opacity: 0.4 },
}));
