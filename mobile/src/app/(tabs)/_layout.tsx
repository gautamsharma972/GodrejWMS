import { Tabs, useRouter } from "expo-router";
import { Pressable, View } from "react-native";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { AppIcon } from "../../components/ui/AppIcon";
import { useAuth } from "../../auth/AuthContext";
import { colors } from "../../theme";

/** Two top-level destinations (Home dashboard, Account/sign-out) - everything else (queues, detail
 * screens, entry forms) is pushed on top of this as a plain stack screen from the root layout, so
 * the tab bar naturally disappears once the user drills in. */
export default function TabsLayout() {
  const insets = useSafeAreaInsets();
  const router = useRouter();
  const { permissions } = useAuth();
  const canChat = permissions.includes("Ai.Chat");
  return (
    <Tabs
      screenOptions={{
        headerShown: false,
        tabBarActiveTintColor: colors.primaryLink,
        tabBarInactiveTintColor: colors.textMuted,
        tabBarStyle: {
          backgroundColor: colors.surface,
          borderTopColor: colors.border,
          borderTopWidth: 1,
          // Grows with the bottom inset (iPhone home indicator, Android 3-button nav) instead of a fixed 64 that sat on top of it.
          height: 56 + Math.max(insets.bottom, 8),
          paddingBottom: Math.max(insets.bottom, 8),
          paddingTop: 7,
        },
        tabBarLabelStyle: { fontSize: 12, fontWeight: "700" },
        tabBarAllowFontScaling: false,
      }}
    >
      <Tabs.Screen
        name="index"
        options={{
          title: "Home",
          tabBarIcon: ({ color, focused }) => <AppIcon name={focused ? "grid" : "grid-outline"} color={color as string} size={22} />,
        }}
      />
      <Tabs.Screen
        name="nexa"
        options={{
          title: "Nexa",
          // Hidden entirely (no gap in the bar) for roles without the Ai.Chat permission.
          // Expo Router refuses `href` and `tabBarButton` together (even `href: undefined`), so only one is ever set.
          ...(canChat
            ? {
                tabBarButton: () => (
              <View style={{ flex: 1, alignItems: "center" }}>
                <Pressable
                  accessibilityRole="button"
                  accessibilityLabel="Ask Nexa"
                  onPress={() => router.push("/assistant")}
                  style={({ pressed }) => ({
                    marginTop: -18,
                    width: 58,
                    height: 58,
                    borderRadius: 29,
                    backgroundColor: colors.primaryLink,
                    alignItems: "center",
                    justifyContent: "center",
                    borderWidth: 4,
                    borderColor: colors.surface,
                    opacity: pressed ? 0.85 : 1,
                    shadowColor: "#000",
                    shadowOpacity: 0.18,
                    shadowRadius: 6,
                    shadowOffset: { width: 0, height: 3 },
                    elevation: 6,
                  })}
                >
                  <AppIcon name="chatbubble-ellipses" color="#ffffff" size={26} />
                </Pressable>
              </View>
            ),
              }
            : { href: null }),
        }}
      />
      <Tabs.Screen
        name="account"
        options={{
          title: "Account",
          tabBarIcon: ({ color, focused }) => (
            <AppIcon name={focused ? "person-circle" : "person-circle-outline"} color={color as string} size={23} />
          ),
        }}
      />
    </Tabs>
  );
}
