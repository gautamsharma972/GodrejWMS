import * as SecureStore from "expo-secure-store";

// Emails that signed in on this phone, newest first, for the sign-in screen's "previously used" list - the way Gmail lists its
// accounts. Only the email is kept: passwords are left to the phone's own password manager (Google Password Manager on Android,
// iCloud Keychain on iOS), which fills them in from the username / password hints on the sign-in fields.
const KEY = "godrejwms.recentLoginEmails";
const MAX = 5;

export async function getRecentEmails(): Promise<string[]> {
  try {
    const raw = await SecureStore.getItemAsync(KEY);
    const list: unknown = raw ? JSON.parse(raw) : [];
    return Array.isArray(list) ? list.filter((e): e is string => typeof e === "string").slice(0, MAX) : [];
  } catch {
    return [];
  }
}

export async function rememberEmail(email: string): Promise<void> {
  const value = email.trim();
  if (!value) return;
  const list = await getRecentEmails();
  const next = [value, ...list.filter((e) => e.toLowerCase() !== value.toLowerCase())].slice(0, MAX);
  await SecureStore.setItemAsync(KEY, JSON.stringify(next));
}

export async function forgetEmail(email: string): Promise<string[]> {
  const next = (await getRecentEmails()).filter((e) => e.toLowerCase() !== email.toLowerCase());
  await SecureStore.setItemAsync(KEY, JSON.stringify(next));
  return next;
}
