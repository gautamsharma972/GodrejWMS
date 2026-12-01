import { Tabs } from "expo-router";
import { useSafeAreaInsets } from "react-native-safe-area-context";
import { AppIcon } from "../../components/ui/AppIcon";
import { colors } from "../../theme";

/** Two top-level destinations (Home dashboard, Account/sign-out) - everything else (queues, detail
 * screens, entry forms) is pushed on top of this as a plain stack screen from the root layout, so
 * the tab bar naturally disappears once the user drills in. */
export default function TabsLayout() {
  const insets = useSafeAreaInsets();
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
