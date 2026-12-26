import { Stack, useRouter } from "expo-router";
import { useEffect, useRef, useState } from "react";
import { Alert, Animated, Image, Keyboard, KeyboardAvoidingView, Linking, Platform, ScrollView, Share, Text, TextInput, TouchableOpacity, View } from "react-native";
import { cancelAssistantAction, confirmAssistantAction, downloadAssistantFile } from "../api/endpoints";
import { ApiError } from "../api/client";
import { useAuth } from "../auth/AuthContext";
import { useAiConsent } from "../chat/aiConsent";
import { addNotice, clearChat, finishAction, loadChat, retry, sendMessage, useChat, type Turn } from "../chat/assistantStore";
import { AiConsentView } from "../components/AiConsentView";
import { AppIcon } from "../components/ui/AppIcon";
import { BarRow } from "../components/ui/BarRow";
import { Button } from "../components/ui/Button";
import { EmptyState } from "../components/ui/EmptyState";
import { FadeInUp } from "../components/ui/FadeInUp";
import { HeaderAccountButton } from "../components/ui/HeaderAccountButton";
import { LoadingView } from "../components/ui/LoadingView";
import { PieChart } from "../components/ui/PieChart";
import { RichText } from "../components/ui/RichText";
import { Screen } from "../components/ui/Screen";
import type { ChatAttachmentDto, ChatImageDto } from "../types/api";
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

/** Photos need native modules too, so the same rule: the camera button only appears in a build that has them. */
type PickerModule = typeof import("expo-image-picker");
type ManipulatorModule = typeof import("expo-image-manipulator");
let Picker: PickerModule | null = null;
let Manipulator: ManipulatorModule | null = null;
try {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  Picker = require("expo-image-picker") as PickerModule;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  Manipulator = require("expo-image-manipulator") as ManipulatorModule;
} catch {
  Picker = null;
}

const MAX_PHOTOS = 3;
/** Long edge sent to the server: enough to read a printed sheet, small enough to upload on warehouse Wi-Fi. */
const PHOTO_EDGE = 1600;

async function toChatImage(uri: string, width: number, height: number): Promise<ChatImageDto | null> {
  if (!Manipulator) return null;
  const context = Manipulator.ImageManipulator.manipulate(uri);
  if (Math.max(width, height) > PHOTO_EDGE) context.resize(width >= height ? { width: PHOTO_EDGE } : { height: PHOTO_EDGE });
  const rendered = await context.renderAsync();
  const saved = await rendered.saveAsync({ format: Manipulator.SaveFormat.JPEG, compress: 0.8, base64: true });
  return saved.base64 ? { mediaType: "image/jpeg", data: saved.base64 } : null;
}

const photoUri = (p: ChatImageDto) => `data:${p.mediaType};base64,${p.data}`;

/** Languages offered for speaking: the phone's engine decides which are actually available. */
const VOICE_LANGUAGES = [
  { label: "EN", code: "en-IN" },
  { label: "हिं", code: "hi-IN" },
  { label: "मरा", code: "mr-IN" },
];

/** What to tell the user for each speech-recognition error (Android SpeechRecognizer / Web Speech codes). */
const VOICE_ERRORS: Record<string, string> = {
  "no-speech": "Didn't catch anything. Tap the mic and speak right away.",
  "speech-timeout": "Didn't catch anything. Tap the mic and speak right away.",
  "audio-capture": "The microphone is busy or not available. Close other apps using it (calls, recorders) and try again.",
  network: "Voice input needs an internet connection. Check the connection and try again.",
  "language-not-supported": "This language is not available for voice on this phone. Switch to EN, or add it in the phone's Google voice settings.",
  "service-not-allowed": "Voice input needs Google's speech service on this phone. Install or update the Google app, or use the keyboard's mic.",
  busy: "Voice input is busy. Wait a moment and tap the mic again.",
  "no-match": "Could not understand that. Try again a little slower.",
};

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
/**
 * Android draws edge-to-edge, so the system no longer resizes the window for the keyboard and it would cover the message box.
 * This returns how far the content must be lifted (the keyboard height); 0 on iOS,
 * where KeyboardAvoidingView does the job.
 */
function useAndroidKeyboardLift(): number {
  const [height, setHeight] = useState(0);
  useEffect(() => {
    if (Platform.OS !== "android") return;
    const show = Keyboard.addListener("keyboardDidShow", (e) => setHeight(e.endCoordinates.height));
    const hide = Keyboard.addListener("keyboardDidHide", () => setHeight(0));
    return () => {
      show.remove();
      hide.remove();
    };
  }, []);
  return height;
}

/** Nothing of the chat is mounted - so nothing can be sent - until we know the data stays with us or the person has allowed it to leave. */
export default function AssistantScreen() {
  const { token, user } = useAuth();
  const router = useRouter();
  const consent = useAiConsent(token, user?.userId);
  const leave = () => (router.canGoBack() ? router.back() : router.replace("/"));

  if (consent.status === "allowed") return <AssistantChat />;
  return (
    <Screen>
      {consent.status === "checking" ? (
        <LoadingView />
      ) : consent.status === "ask" && consent.company ? (
        <AiConsentView company={consent.company} onAllow={consent.allow} onDecline={leave} />
      ) : (
        <View style={styles.offline}>
          <EmptyState icon="cloud-offline-outline" title="Could not reach the server" subtitle="Check your connection and try again." />
          <Button title="Try again" onPress={consent.retry} fullWidth={false} />
        </View>
      )}
    </Screen>
  );
}

function AssistantChat() {
  const { token, user, permissions } = useAuth();
  const { turns, busy, loaded } = useChat();
  const [draft, setDraft] = useState("");
  const scroller = useRef<ScrollView>(null);
  const keyboardLift = useAndroidKeyboardLift();
  const [showJump, setShowJump] = useState(false);
  const atBottom = useRef(true);

  // The conversation lives in the store (saved on the phone), so it is still here after leaving the screen or restarting the app.
  useEffect(() => {
    if (user?.userId) void loadChat(user.userId);
  }, [user?.userId]);

  const [listening, setListening] = useState(false);
  const [voiceLang, setVoiceLang] = useState(0);
  const [voiceNote, setVoiceNote] = useState<string | null>(null);
  // Spoken words are added after whatever was already typed, and the box updates as the person speaks.
  const voiceBase = useRef("");
  const draftRef = useRef("");
  draftRef.current = draft;
  useSpeechEvent("start", () => setListening(true));
  useSpeechEvent("end", () => setListening(false));
  useSpeechEvent("result", (e) => {
    const spoken = (e.results ?? []).map((r) => r.transcript).join(" ").trim();
    if (spoken) setDraft((voiceBase.current + spoken).slice(0, 2000));
  });
  // When the microphone was refused for good ("Don't allow" twice), Android no longer shows the prompt: the note then offers the app's settings.
  const [voiceSettings, setVoiceSettings] = useState(false);
  useSpeechEvent("error", (e) => {
    setListening(false);
    if (e.error === "aborted") return; // stopped by the user
    if (e.error === "not-allowed") {
      setVoiceSettings(true);
      setVoiceNote("The microphone is blocked for Godrej WMS. Allow it in Settings → Permissions → Microphone, then tap the mic again.");
      return;
    }
    setVoiceSettings(false);
    setVoiceNote(VOICE_ERRORS[e.error] ?? "Could not start voice input. Try again, or use the keyboard's mic.");
  });

  const toggleMic = async () => {
    if (!Speech) return;
    setVoiceNote(null);
    setVoiceSettings(false);
    if (listening) {
      Speech.ExpoSpeechRecognitionModule.stop();
      return;
    }
    try {
      if (!Speech.ExpoSpeechRecognitionModule.isRecognitionAvailable()) {
        setVoiceNote("Voice input needs Google's speech service on this phone. Install or update the Google app (or Speech Recognition & Synthesis), or use the keyboard's mic.");
        return;
      }
      const permission = await Speech.ExpoSpeechRecognitionModule.requestPermissionsAsync();
      if (!permission.granted) {
        setVoiceSettings(!permission.canAskAgain);
        setVoiceNote(permission.canAskAgain
          ? "Voice input needs the microphone. Tap the mic again and choose \"While using the app\"."
          : "The microphone is blocked for Godrej WMS. Allow it in Settings → Permissions → Microphone, then tap the mic again.");
        return;
      }
      voiceBase.current = draftRef.current.trim() ? draftRef.current.trimEnd() + " " : "";
      Speech.ExpoSpeechRecognitionModule.start({ lang: VOICE_LANGUAGES[voiceLang].code, interimResults: true, continuous: false });
    } catch {
      setListening(false);
      setVoiceNote("Could not start voice input. Try again, or use the keyboard's mic.");
    }
  };
  const suggestions = suggestionsFor(permissions);

  const [photos, setPhotos] = useState<ChatImageDto[]>([]);
  const addPhotos = async (source: "camera" | "gallery") => {
    if (!Picker) return;
    setVoiceNote(null);
    try {
      if (source === "camera" && !(await Picker.requestCameraPermissionsAsync()).granted) {
        setVoiceNote("Allow the camera in Settings to take a photo.");
        return;
      }
      const result =
        source === "camera"
          ? await Picker.launchCameraAsync({ mediaTypes: ["images"], quality: 1 })
          : await Picker.launchImageLibraryAsync({ mediaTypes: ["images"], quality: 1, allowsMultipleSelection: true, selectionLimit: MAX_PHOTOS });
      if (result.canceled) return;
      const ready: ChatImageDto[] = [];
      for (const asset of result.assets.slice(0, MAX_PHOTOS)) {
        const photo = await toChatImage(asset.uri, asset.width, asset.height);
        if (photo) ready.push(photo);
      }
      setPhotos((current) => [...current, ...ready].slice(0, MAX_PHOTOS));
    } catch {
      setVoiceNote("Could not read that photo. Try another one.");
    }
  };

  const choosePhoto = () =>
    Alert.alert("Add a photo", "Nexa reads the photo to answer, or to prepare an entry for you to confirm.", [
      { text: "Take photo", onPress: () => void addPhotos("camera") },
      { text: "Choose from gallery", onPress: () => void addPhotos("gallery") },
      { text: "Cancel", style: "cancel" },
    ]);

  const send = (text: string, withPhotos: ChatImageDto[] = []) => {
    if (!token || (!text.trim() && withPhotos.length === 0) || busy) return;
    lightTap();
    setDraft("");
    setPhotos([]);
    atBottom.current = true;
    void sendMessage(token, text, withPhotos).then(() => successPulse());
  };

  const [acting, setActing] = useState(false);
  const decide = async (turnId: number, actionId: string, confirm: boolean) => {
    if (!token || acting) return;
    setActing(true);
    atBottom.current = true;
    try {
      if (confirm) {
        const done = await confirmAssistantAction(token, actionId);
        finishAction(turnId, "confirmed", `Confirmed and saved - ${done.title}:\n${done.lines.join("\n")}`);
        successPulse();
      } else {
        await cancelAssistantAction(token, actionId);
        finishAction(turnId, "cancelled", "Cancelled - nothing was saved.");
      }
    } catch (e) {
      addNotice(e instanceof ApiError ? e.message : "Could not reach the server. Check the entry in the app before trying again.");
    } finally {
      setActing(false);
    }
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
      <KeyboardAvoidingView style={[styles.flex, keyboardLift > 0 && { paddingBottom: keyboardLift }]} behavior={Platform.OS === "ios" ? "padding" : undefined} keyboardVerticalOffset={90}>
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
                {t.images?.length ? (
                  <View style={styles.photoRow}>
                    {t.images.map((p, pi) => (
                      <Image key={pi} source={{ uri: photoUri(p) }} style={styles.sentPhoto} accessibilityLabel="Photo you sent" />
                    ))}
                  </View>
                ) : null}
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
                acting={acting}
                onDecide={(actionId, confirm) => void decide(t.id, actionId, confirm)}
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

        {voiceNote ? (
          <View style={styles.voiceNoteRow}>
            <Text style={[styles.voiceNote, { flex: 1 }]}>{voiceNote}</Text>
            {voiceSettings ? (
              <TouchableOpacity onPress={() => void Linking.openSettings()} accessibilityRole="button" accessibilityLabel="Open the app's settings to allow the microphone">
                <Text style={styles.voiceSettings}>Open Settings</Text>
              </TouchableOpacity>
            ) : null}
          </View>
        ) : null}
        {photos.length > 0 ? (
          <View style={styles.pendingPhotos}>
            {photos.map((p, i) => (
              <TouchableOpacity key={i} onPress={() => setPhotos((all) => all.filter((_, x) => x !== i))} accessibilityLabel="Remove photo">
                <Image source={{ uri: photoUri(p) }} style={styles.pendingPhoto} />
                <View style={styles.removePhoto}>
                  <AppIcon name="close" size={12} color={colors.textOnPrimary} />
                </View>
              </TouchableOpacity>
            ))}
          </View>
        ) : null}
        <View style={styles.inputBar}>
          {Picker ? (
            <TouchableOpacity style={styles.mic} onPress={choosePhoto} disabled={busy} accessibilityRole="button" accessibilityLabel="Add a photo">
              <AppIcon name="camera-outline" size={20} color={colors.primary} />
            </TouchableOpacity>
          ) : null}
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
            onSubmitEditing={() => send(draft, photos)}
            maxLength={2000}
          />
          <TouchableOpacity
            style={[styles.send, ((!draft.trim() && photos.length === 0) || busy) && styles.sendDisabled]}
            disabled={(!draft.trim() && photos.length === 0) || busy}
            onPress={() => send(draft, photos)}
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
  acting,
  onDecide,
}: {
  turn: Turn;
  isLast: boolean;
  onDownload: (a: ChatAttachmentDto) => void;
  onRetry: () => void;
  onRefresh: () => void;
  acting: boolean;
  onDecide: (actionId: string, confirm: boolean) => void;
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
              a.type === "confirm" ? (
                <ConfirmCard key={i} a={a} done={turn.action} acting={acting} onDecide={onDecide} />
              ) : (
                <Attachment key={i} a={a} onDownload={() => onDownload(a)} />
              )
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

/** A change Nexa prepared. Nothing is saved until the user taps Confirm. */
function ConfirmCard({
  a,
  done,
  acting,
  onDecide,
}: {
  a: ChatAttachmentDto;
  done?: "confirmed" | "cancelled";
  acting: boolean;
  onDecide: (actionId: string, confirm: boolean) => void;
}) {
  return (
    <View style={styles.attachment}>
      <Text style={styles.attachTitle}>{a.title}</Text>
      <Text style={styles.footer}>
        Preview only - nothing has been saved yet. {a.totalCount > 0 ? `${a.totalCount} problem(s) found - review them before confirming.` : "No problems found."}
      </Text>
      {(a.rows ?? []).map((row, i) => (
        <Text key={i} style={styles.confirmLine}>
          • {row[0]}
        </Text>
      ))}
      {done ? (
        <Text style={styles.confirmDone}>{done === "confirmed" ? "Confirmed" : "Cancelled"}</Text>
      ) : a.actionId && a.canConfirm ? (
        <View style={styles.confirmActions}>
          <TouchableOpacity style={[styles.confirmBtn, acting && styles.sendDisabled]} disabled={acting} onPress={() => onDecide(a.actionId!, true)} accessibilityRole="button">
            <Text style={styles.downloadText}>{acting ? "Working…" : "Confirm"}</Text>
          </TouchableOpacity>
          <TouchableOpacity disabled={acting} onPress={() => onDecide(a.actionId!, false)} hitSlop={8} accessibilityRole="button">
            <Text style={styles.savedAction}>Cancel</Text>
          </TouchableOpacity>
        </View>
      ) : null}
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
  offline: { alignItems: "center", gap: spacing.xl },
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
  voiceNoteRow: { flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingRight: spacing.lg },
  voiceSettings: { ...typography.label, color: colors.primary, fontWeight: "800", textDecorationLine: "underline", paddingTop: spacing.xs },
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
  photoRow: { flexDirection: "row", flexWrap: "wrap", gap: spacing.xs, marginBottom: spacing.xs },
  sentPhoto: { width: 110, height: 110, borderRadius: radius.lg },
  pendingPhotos: { flexDirection: "row", gap: spacing.md, paddingHorizontal: spacing.lg, paddingVertical: spacing.sm, backgroundColor: colors.surface },
  pendingPhoto: { width: 60, height: 60, borderRadius: radius.lg, borderWidth: 1, borderColor: colors.border },
  removePhoto: { position: "absolute", top: -4, right: -4, width: 20, height: 20, borderRadius: 10, backgroundColor: colors.danger, alignItems: "center", justifyContent: "center" },
  confirmLine: { ...typography.body, color: colors.textPrimary, marginTop: spacing.xs },
  confirmActions: { flexDirection: "row", alignItems: "center", gap: spacing.md, marginTop: spacing.md },
  confirmBtn: { backgroundColor: colors.primary, borderRadius: radius.pill, paddingVertical: spacing.sm, paddingHorizontal: spacing.lg },
  confirmDone: { ...typography.subtitle, color: colors.textMuted, marginTop: spacing.md },
}));
