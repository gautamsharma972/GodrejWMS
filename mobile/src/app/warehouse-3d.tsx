import { useMemo, useRef, useState } from "react";
import { ActivityIndicator, StyleSheet, Text, TouchableOpacity, View } from "react-native";
import { WebView, type WebViewMessageEvent } from "react-native-webview";
import { API_BASE_URL } from "../api/client";
import { useAuth } from "../auth/AuthContext";
import { colors, spacing, typography } from "../theme";

/**
 * Warehouse 3D. The same viewer as the web page (/warehouse-3d) - one copy of the code, served by the API at /viewer3d - so the
 * app and the web always show the same model: racks, floor areas and gangways as on the heatmap, every pallet's load with material
 * code, description and PKM, Walk and Lift (up to level 6) modes and the pallet details. The sign-in token is handed to the viewer
 * in the page (never in the URL); the viewer reads /api/warehouse-3d with it. Read-only.
 */
export default function Warehouse3DScreen() {
  const { token, permissions, logout } = useAuth();
  const webRef = useRef<WebView>(null);
  const [failed, setFailed] = useState<string | null>(null);
  const canView = permissions.includes("Menu.ViewWarehouse3D");

  const injected = useMemo(
    () => `window.__WMS3D = ${JSON.stringify({ token, host: "app", apiBase: "" })}; true;`,
    [token],
  );

  if (!canView) {
    return (
      <View style={styles.center}>
        <Text style={styles.message}>You do not have access to the warehouse 3D view.</Text>
      </View>
    );
  }

  const onMessage = (event: WebViewMessageEvent) => {
    try {
      const message = JSON.parse(event.nativeEvent.data) as { type?: string };
      if (message.type === "unauthorized") void logout();
    } catch {
      // Not a message from the viewer; ignore.
    }
  };

  if (failed) {
    return (
      <View style={styles.center}>
        <Text style={styles.message}>{failed}</Text>
        <TouchableOpacity
          style={styles.retry}
          onPress={() => {
            setFailed(null);
            webRef.current?.reload();
          }}
        >
          <Text style={styles.retryText}>Try again</Text>
        </TouchableOpacity>
      </View>
    );
  }

  return (
    <View style={styles.page}>
      <WebView
        ref={webRef}
        source={{ uri: `${API_BASE_URL}/viewer3d/index.html?host=app&v=21` }}
        injectedJavaScriptBeforeContentLoaded={injected}
        onMessage={onMessage}
        originWhitelist={[API_BASE_URL]}
        javaScriptEnabled
        domStorageEnabled
        setSupportMultipleWindows={false}
        allowsInlineMediaPlayback={false}
        startInLoadingState
        renderLoading={() => (
          <View style={styles.loading}>
            <ActivityIndicator color={colors.primary} />
          </View>
        )}
        onError={(e) => setFailed(`Could not open the 3D view: ${e.nativeEvent.description}`)}
        onHttpError={(e) => setFailed(`Could not open the 3D view (${e.nativeEvent.statusCode}).`)}
        style={styles.web}
      />
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: "#e8edf3" },
  web: { flex: 1, backgroundColor: "#e8edf3" },
  loading: { position: "absolute", top: 0, left: 0, right: 0, bottom: 0, alignItems: "center", justifyContent: "center", backgroundColor: "#e8edf3" },
  center: { flex: 1, alignItems: "center", justifyContent: "center", padding: spacing.lg, backgroundColor: colors.background },
  message: { ...typography.body, color: colors.textPrimary, textAlign: "center" },
  retry: { marginTop: spacing.md, paddingHorizontal: spacing.lg, paddingVertical: spacing.sm, borderRadius: 10, backgroundColor: colors.primary },
  retryText: { ...typography.body, color: "#fff", fontWeight: "700" },
});
