import { Alert, Linking } from "react-native";

export const PRIVACY_POLICY_URL = "https://gcpl.logivue.in/privacy";

export function openPrivacyPolicy(): void {
  Linking.openURL(PRIVACY_POLICY_URL).catch(() => Alert.alert("Could not open the page", `You can read it at ${PRIVACY_POLICY_URL}`));
}
