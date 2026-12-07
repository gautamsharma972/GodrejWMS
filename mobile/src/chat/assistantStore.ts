import { Directory, File, Paths } from "expo-file-system";
import { useSyncExternalStore } from "react";
import { ApiError } from "../api/client";
import { chatWithAssistant } from "../api/endpoints";
import type { ChatAttachmentDto, ChatImageDto } from "../types/api";

export interface Turn {
  id: number;
  role: "user" | "assistant";
  text: string;
  attachments: ChatAttachmentDto[];
  isError?: boolean;
  pending?: boolean;
  suggestions?: string[];
  /** Set when the server answered from its short-term memory (same question moments ago): how old the answer is. */
  savedMinutes?: number;
  /** The question this answer belongs to, so "Try again" / "Refresh" know what to ask. */
  question?: string;
  /** Photos sent with a question. Kept in memory only (never written to the saved chat). */
  images?: ChatImageDto[];
  /** What the user did with a prepared change on this answer. */
  action?: "confirmed" | "cancelled";
}

interface State {
  userId: string | null;
  turns: Turn[];
  busy: boolean;
  loaded: boolean;
}

/** A saved chat older than this is dropped on open: yesterday's stock numbers should not look current. */
const MAX_AGE_MS = 24 * 60 * 60 * 1000;
/** Keep the file small; the oldest turns go first. */
const MAX_SAVED_TURNS = 60;

let state: State = { userId: null, turns: [], busy: false, loaded: false };
let nextId = 1;
const listeners = new Set<() => void>();

function set(patch: Partial<State>) {
  state = { ...state, ...patch };
  listeners.forEach((l) => l());
}

const dir = () => new Directory(Paths.document, "nexa-chat");
const fileFor = (userId: string) => new File(dir(), `${userId.replace(/[^A-Za-z0-9_-]/g, "_")}.json`);

async function persist() {
  if (!state.userId) return;
  try {
    if (!dir().exists) dir().create({ intermediates: true });
    const file = fileFor(state.userId);
    if (!file.exists) file.create();
    const turns = state.turns.filter((t) => !t.pending).slice(-MAX_SAVED_TURNS).map((t) => ({ ...t, images: undefined }));
    file.write(JSON.stringify({ savedAt: Date.now(), turns }));
  } catch {
    // Saving is a convenience; the chat still works without it.
  }
}

/** Loads this user's saved chat (once per sign-in). A different user, an expired or unreadable file starts clean. */
export async function loadChat(userId: string) {
  if (state.userId === userId && state.loaded) return;
  set({ userId, turns: [], busy: false, loaded: false });
  let turns: Turn[] = [];
  try {
    const file = fileFor(userId);
    if (file.exists) {
      const saved = JSON.parse(await file.text()) as { savedAt: number; turns: Turn[] };
      if (Date.now() - saved.savedAt < MAX_AGE_MS) {
        turns = saved.turns.filter((t) => !t.pending);
        nextId = turns.reduce((m, t) => Math.max(m, t.id), 0) + 1;
      } else {
        file.delete();
      }
    }
  } catch {
    turns = [];
  }
  if (state.userId === userId) set({ turns, loaded: true });
}

export async function clearChat() {
  set({ turns: [], busy: false });
  if (!state.userId) return;
  try {
    const file = fileFor(state.userId);
    if (file.exists) file.delete();
  } catch {
    // nothing to remove
  }
}

/** Sign-out: every saved chat on the phone goes, whoever it belonged to. */
export function wipeAllChats() {
  state = { userId: null, turns: [], busy: false, loaded: false };
  listeners.forEach((l) => l());
  try {
    if (dir().exists) dir().delete();
  } catch {
    // already gone
  }
}

const SAVED_NOTE = /\n*[_*]Saved answer from about (\d+) minutes? ago\.[^_*]*[_*]\s*$/;

/** The server may append a "saved answer" note; it becomes a small badge in the UI instead of part of the text. */
function splitSavedNote(text: string): { text: string; savedMinutes?: number } {
  const m = SAVED_NOTE.exec(text);
  return m ? { text: text.replace(SAVED_NOTE, "").trimEnd(), savedMinutes: Number(m[1]) } : { text };
}

/** Asks Nexa. Runs in the store, not in the screen, so leaving the screen mid-answer never loses the reply. */
export async function sendMessage(token: string, text: string, images?: ChatImageDto[]) {
  const q = text.trim() || (images?.length ? "What is in this image?" : "");
  if (!q || state.busy) return;
  const userTurn: Turn = { id: nextId++, role: "user", text: q, attachments: [], images: images?.length ? images : undefined };
  const pendingId = nextId++;
  // Only earlier turns' text goes back to the server; anything fetched is re-fetched if a follow-up needs it.
  const history = [...state.turns, userTurn].filter((t) => !t.isError && !t.pending).map((t) => ({ role: t.role, text: t.text, images: t.images }));
  // Only the newest photos go to the server (it reads no older ones), so a follow-up never uploads them all again.
  const newest = history.map((m) => !!m.images).lastIndexOf(true);
  history.forEach((m, i) => {
    if (i !== newest) m.images = undefined;
  });
  set({ turns: [...state.turns, userTurn, { id: pendingId, role: "assistant", text: "", attachments: [], pending: true }], busy: true });
  void persist();
  const replace = (turn: Turn) => set({ turns: state.turns.map((x) => (x.id === pendingId ? turn : x)), busy: false });
  try {
    const reply = await chatWithAssistant(token, history);
    const { text: body, savedMinutes } = splitSavedNote(reply.text);
    replace({ id: pendingId, role: "assistant", text: body, attachments: reply.attachments, suggestions: reply.suggestions ?? [], savedMinutes, question: q });
  } catch (e) {
    const message = e instanceof ApiError ? e.message : "Could not reach the server. Check your connection and try again.";
    replace({ id: pendingId, role: "assistant", text: message, attachments: [], isError: true, question: q });
  }
  void persist();
}

/** Re-asks the question behind an error or a saved answer; the old answer is replaced, not stacked. */
export async function retry(token: string, turnId: number, fresh: boolean) {
  const index = state.turns.findIndex((t) => t.id === turnId);
  const turn = state.turns[index];
  if (!turn?.question || state.busy) return;
  const images = state.turns[index - 1]?.images;
  // Drop the failed/saved answer and the question before it; sendMessage adds both again.
  set({ turns: state.turns.filter((_, i) => i < index - 1 || i > index) });
  await sendMessage(token, fresh ? `${turn.question} (refresh)` : turn.question, images);
}

/** Records the Confirm/Cancel on an answer's prepared change, so its buttons never come back, and says what happened. */
export function finishAction(turnId: number, action: "confirmed" | "cancelled", message: string) {
  const turns = state.turns.map((t) => (t.id === turnId ? { ...t, action } : t));
  set({ turns: [...turns, { id: nextId++, role: "assistant", text: message, attachments: [] }] });
  void persist();
}

/** Adds an assistant-side notice (e.g. a failed download) without calling the server. */
export function addNotice(text: string) {
  set({ turns: [...state.turns, { id: nextId++, role: "assistant", text, attachments: [], isError: true }] });
  void persist();
}

const subscribe = (l: () => void) => {
  listeners.add(l);
  return () => listeners.delete(l);
};

export function useChat(): State {
  return useSyncExternalStore(subscribe, () => state);
}
