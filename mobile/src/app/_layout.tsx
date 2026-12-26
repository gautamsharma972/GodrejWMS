import { Stack, useRouter, useSegments } from "expo-router";
import { useEffect } from "react";
import { StatusBar } from "expo-status-bar";
import { View } from "react-native";
import { AuthProvider, useAuth } from "../auth/AuthContext";
import { HeaderAccountButton } from "../components/ui/HeaderAccountButton";
import { LoadingView } from "../components/ui/LoadingView";
import { colors, statusBarStyle } from "../theme";
import { ThemeProvider, useTheme } from "../theme/ThemeContext";

function RootNavigator() {
  const { isLoading, token } = useAuth();
  // Bumps when the theme changes; used as a key so every screen draws again with the new palette.
  const { version } = useTheme();
  const segments = useSegments();
  const router = useRouter();

  useEffect(() => {
    if (isLoading) return;
    const onLoginScreen = segments[0] === "login";
    if (!token && !onLoginScreen) {
      router.replace("/login");
    } else if (token && onLoginScreen) {
      router.replace("/");
    }
  }, [isLoading, token, segments, router]);

  if (isLoading) {
    return (
      <View style={{ flex: 1, backgroundColor: colors.background }}>
        <LoadingView />
      </View>
    );
  }

  return (
    <>
    <StatusBar style={statusBarStyle()} />
    <Stack
      key={version}
      screenOptions={{
        headerStyle: { backgroundColor: colors.surface },
        headerTintColor: colors.textPrimary,
        headerTitleStyle: { fontWeight: "800", fontSize: 17 },
        headerShadowVisible: false,
        // iOS labels the back button with the previous route's name, which for Home is the group folder "(tabs)". Show just the arrow.
        headerBackButtonDisplayMode: "minimal",
        contentStyle: { backgroundColor: colors.background },
        headerRight: () => <HeaderAccountButton />,
      }}
    >
      <Stack.Screen name="login" options={{ headerShown: false }} />
      <Stack.Screen name="(tabs)" options={{ headerShown: false }} />
      <Stack.Screen name="inward-entry" options={{ title: "Record Inward" }} />
      <Stack.Screen name="inward-result" options={{ title: "Allocation Result" }} />
      <Stack.Screen name="inward-history" options={{ title: "Inward History" }} />
      <Stack.Screen name="inward-detail/[id]" options={{ title: "GRN Detail" }} />
      <Stack.Screen name="pending-inward" options={{ title: "Pending Inward" }} />
      <Stack.Screen name="pending-pullout" options={{ title: "Pending Pull-out" }} />
      <Stack.Screen name="picker-putaway-queue" options={{ title: "Picker Put-away" }} />
      <Stack.Screen name="picker-putaway/[id]" options={{ title: "Picker Put-away" }} />
      <Stack.Screen name="inward-putaway-queue" options={{ title: "Inward Putaway Queue" }} />
      <Stack.Screen name="inward-putaway/[id]" options={{ title: "Confirm Putaway" }} />
      <Stack.Screen name="pullout-queue" options={{ title: "Pullout Queue" }} />
      <Stack.Screen name="pullout/[id]" options={{ title: "Confirm Pullout" }} />
      <Stack.Screen name="productivity/index" options={{ title: "Productivity analysis" }} />
      <Stack.Screen name="consolidated-picklist/index" options={{ title: "Consolidated Pick-list" }} />
      <Stack.Screen name="consolidated-picklist/[key]" options={{ title: "Consolidated Pick-list" }} />
      <Stack.Screen name="cycle-count-queue" options={{ title: "Cycle Count" }} />
      <Stack.Screen name="cycle-count/[id]" options={{ title: "Cycle Count" }} />
      <Stack.Screen name="assistant" options={{ title: "Ask Nexa" }} />
      <Stack.Screen name="reports/index" options={{ title: "Reports" }} />
      <Stack.Screen name="reports/[key]" options={{ title: "Report" }} />
      <Stack.Screen name="warehouse-3d" options={{ title: "Warehouse 3D" }} />
    </Stack>
    </>
  );
}

export default function RootLayout() {
  return (
    <ThemeProvider>
      <AuthProvider>
        <RootNavigator />
      </AuthProvider>
    </ThemeProvider>
  );
}
