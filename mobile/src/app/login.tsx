import { LinearGradient } from "expo-linear-gradient";
import * as Location from "expo-location";
import { StatusBar } from "expo-status-bar";
import { useEffect, useRef, useState } from "react";
import {
  Animated,
  Image,
  KeyboardAvoidingView,
  Platform,
  Pressable,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from "react-native";
import { ApiError } from "../api/client";
import { useAuth } from "../auth/AuthContext";
import { forgetEmail, getRecentEmails, rememberEmail } from "../auth/recentAccounts";
import { AppIcon } from "../components/ui/AppIcon";
import { Button } from "../components/ui/Button";
import { FadeInUp } from "../components/ui/FadeInUp";
import { Screen } from "../components/ui/Screen";
import { colors, radius, shadow, spacing, typography, themed, statusBarStyle } from "../theme";

export default function LoginScreen() {
  const { login } = useAuth();
  const emailRef = useRef<TextInput>(null);
  const passwordRef = useRef<TextInput>(null);
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [shake] = useState(() => new Animated.Value(0));
  const [recentEmails, setRecentEmails] = useState<string[]>([]);
  const [emailFocused, setEmailFocused] = useState(false);

  useEffect(() => {
    let live = true;
    getRecentEmails().then((list) => live && setRecentEmails(list));
    return () => {
      live = false;
    };
  }, []);

  // Accounts used before on this phone that match what is typed (all of them while the field is empty).
  const typed = email.trim().toLowerCase();
  const suggestions = recentEmails.filter((e) => e.toLowerCase() !== typed && e.toLowerCase().includes(typed));
  const pickEmail = (value: string) => {
    setEmail(value);
    setError(null);
    // The phone's password manager offers the saved password for this account on the password field.
    passwordRef.current?.focus();
  };

  useEffect(() => {
    if (!error) return;
    shake.setValue(0);
    Animated.sequence([
      Animated.timing(shake, { toValue: 1, duration: 55, useNativeDriver: true }),
      Animated.timing(shake, { toValue: -1, duration: 55, useNativeDriver: true }),
      Animated.timing(shake, { toValue: 1, duration: 55, useNativeDriver: true }),
      Animated.timing(shake, { toValue: -1, duration: 55, useNativeDriver: true }),
      Animated.timing(shake, { toValue: 0, duration: 55, useNativeDriver: true }),
    ]).start();
  }, [error, shake]);

  // Only Pickers signing in at a geofenced warehouse actually need this - everyone else's coords
  // are simply ignored server-side. Requesting it unconditionally (rather than only after a
  // "location required" rejection) avoids a second round trip for the common case. A denied
  // permission or unavailable fix just means we sign in without coords, same as an older app build.
  const getCoords = async (): Promise<{ latitude: number; longitude: number } | undefined> => {
    try {
      const { status } = await Location.requestForegroundPermissionsAsync();
      if (status !== "granted") return undefined;
      const position = await Location.getCurrentPositionAsync({});
      return { latitude: position.coords.latitude, longitude: position.coords.longitude };
    } catch {
      return undefined;
    }
  };

  const handleSubmit = async () => {
    setError(null);
    if (!email.trim()) {
      setError("Email address is required.");
      return;
    }
    if (!password) {
      setError("Password is required.");
      return;
    }

    setIsSubmitting(true);
    try {
      const coords = await getCoords();
      await login(email.trim(), password, coords);
      // Remembered only after a successful sign-in, so a mistyped email never lands in the list.
      rememberEmail(email).catch(() => undefined);
    } catch (err) {
      if (err instanceof ApiError && err.status === 403) {
        setError(err.message);
      } else if (err instanceof ApiError && err.status === 401) {
        setError("Invalid login attempt.");
      } else {
        setError("Unable to sign in. Check your connection and try again.");
      }
    } finally {
      setIsSubmitting(false);
    }
  };

  return (
    <Screen edges={["top", "bottom"]} style={styles.screen}>
      <StatusBar style={statusBarStyle()} />
      <LinearGradient
        pointerEvents="none"
        colors={[colors.authBg1, colors.authBg2, colors.authBg3]}
        locations={[0, 0.55, 1]}
        start={{ x: 0, y: 0 }}
        end={{ x: 1, y: 1 }}
        style={StyleSheet.absoluteFill}
      />
      <View pointerEvents="none" style={styles.glowTop} />
      <View pointerEvents="none" style={styles.glowBottom} />

      <KeyboardAvoidingView behavior={Platform.OS === "ios" ? "padding" : "height"} style={styles.flex}>
        <ScrollView
          contentContainerStyle={styles.content}
          keyboardShouldPersistTaps="handled"
          showsVerticalScrollIndicator={false}
          bounces={false}
        >
          <FadeInUp style={styles.brandBlock}>
            <Image
              source={require("../../assets/app-logo.png")}
              style={styles.brandLogo}
              resizeMode="contain"
              accessibilityLabel="Godrej WMS"
            />
            <Text style={styles.brandTitle}>Godrej WMS</Text>
            <Text style={styles.brandSubtitle}>WAREHOUSE MANAGEMENT SYSTEM</Text>
          </FadeInUp>

          <FadeInUp delay={80} style={styles.welcomeBlock}>
            <Text style={styles.heroTitle}>Welcome back</Text>
            <Text style={styles.heroSubtitle}>Sign in to continue your assigned warehouse tasks.</Text>
          </FadeInUp>

          <FadeInUp delay={140} style={styles.card}>
            <Text style={styles.cardTitle}>Sign in</Text>
            <Text style={styles.cardSubtitle}>Use your authorized WMS account.</Text>

            <Animated.View
              style={[
                styles.form,
                { transform: [{ translateX: shake.interpolate({ inputRange: [-1, 1], outputRange: [-8, 8] }) }] },
              ]}
            >
              <Text style={styles.label}>Email address</Text>
              <Pressable style={styles.inputShell} onPress={() => emailRef.current?.focus()}>
                <AppIcon name="mail-outline" size={19} color={colors.textSecondary} />
                <TextInput
                  ref={emailRef}
                  style={styles.input}
                  value={email}
                  onChangeText={setEmail}
                  autoCapitalize="none"
                  autoCorrect={false}
                  autoComplete="username"
                  textContentType="username"
                  importantForAutofill="yes"
                  keyboardType="email-address"
                  onFocus={() => setEmailFocused(true)}
                  onBlur={() => setEmailFocused(false)}
                  placeholder="name@company.com"
                  placeholderTextColor={colors.textMuted}
                  showSoftInputOnFocus
                  returnKeyType="next"
                  onSubmitEditing={() => passwordRef.current?.focus()}
                />
              </Pressable>

              {suggestions.length > 0 && (emailFocused || !email) ? (
                <View style={styles.recentList} accessibilityLabel="Previously used accounts">
                  {suggestions.map((value) => (
                    <View key={value} style={styles.recentRow}>
                      <Pressable
                        style={styles.recentPick}
                        onPress={() => pickEmail(value)}
                        accessibilityRole="button"
                        accessibilityLabel={`Sign in as ${value}`}
                      >
                        <AppIcon name="person-circle-outline" size={22} color={colors.primary} />
                        <Text style={styles.recentEmail} numberOfLines={1}>{value}</Text>
                      </Pressable>
                      <Pressable
                        hitSlop={10}
                        onPress={() => forgetEmail(value).then(setRecentEmails)}
                        accessibilityRole="button"
                        accessibilityLabel={`Remove ${value} from this list`}
                      >
                        <AppIcon name="close" size={18} color={colors.textMuted} />
                      </Pressable>
                    </View>
                  ))}
                </View>
              ) : null}

              <Text style={[styles.label, styles.passwordLabel]}>Password</Text>
              <View style={styles.inputShell}>
                <AppIcon name="lock-closed-outline" size={19} color={colors.textSecondary} />
                <TextInput
                  ref={passwordRef}
                  style={styles.input}
                  value={password}
                  onChangeText={setPassword}
                  secureTextEntry={!showPassword}
                  autoCapitalize="none"
                  autoComplete="password"
                  textContentType="password"
                  importantForAutofill="yes"
                  placeholder="Enter your password"
                  placeholderTextColor={colors.textMuted}
                  showSoftInputOnFocus
                  returnKeyType="go"
                  onSubmitEditing={handleSubmit}
                />
                <Pressable
                  accessibilityRole="button"
                  accessibilityLabel={showPassword ? "Hide password" : "Show password"}
                  hitSlop={10}
                  onPress={() => setShowPassword((visible) => !visible)}
                  style={styles.visibilityButton}
                >
                  <AppIcon name={showPassword ? "eye-off-outline" : "eye-outline"} size={20} color={colors.textSecondary} />
                </Pressable>
              </View>

              {error ? (
                <View accessibilityRole="alert" style={styles.errorBanner}>
                  <AppIcon name="alert-circle-outline" size={19} color={colors.dangerText} />
                  <Text style={styles.errorText}>{error}</Text>
                </View>
              ) : null}

              <Button
                title="Sign in"
                onPress={handleSubmit}
                loading={isSubmitting}
                disabled={isSubmitting}
                icon={<AppIcon name="arrow-forward" size={19} color={colors.textOnPrimary} />}
                size="lg"
                style={styles.submitButton}
              />
            </Animated.View>
          </FadeInUp>

          <View style={styles.footerRow}>
            <AppIcon name="shield-checkmark-outline" size={15} color={colors.textSecondary} />
            <Text style={styles.footerText}>Protected role-based access</Text>
          </View>
          <Text style={styles.copyright}>© Nexspire Tech, 2026 · v1.1{"\n"}All rights reserved</Text>
        </ScrollView>
      </KeyboardAvoidingView>
    </Screen>
  );
}

const styles = themed(() => ({
  screen: { backgroundColor: colors.authBg1 },
  flex: { flex: 1 },
  content: {
    flexGrow: 1,
    width: "100%",
    maxWidth: 520,
    alignSelf: "center",
    justifyContent: "center",
    paddingHorizontal: spacing.xl,
    paddingTop: spacing.xl,
    paddingBottom: spacing.lg,
  },
  glowTop: {
    position: "absolute",
    top: -150,
    right: -120,
    width: 340,
    height: 340,
    borderRadius: 170,
    backgroundColor: colors.authGlowA,
  },
  glowBottom: {
    position: "absolute",
    bottom: -180,
    left: -150,
    width: 360,
    height: 360,
    borderRadius: 180,
    backgroundColor: colors.authGlowB,
  },
  brandBlock: { alignItems: "center", justifyContent: "center", marginBottom: spacing.lg },
  brandLogo: { width: 112, height: 112, borderRadius: 26 },
  brandTitle: {
    ...typography.display,
    fontSize: 26,
    color: colors.textPrimary,
    marginTop: spacing.sm,
    letterSpacing: -0.4,
  },
  brandSubtitle: {
    ...typography.label,
    fontSize: 11,
    color: colors.textSecondary,
    letterSpacing: 1.4,
    marginTop: 4,
  },
  welcomeBlock: { alignItems: "center", marginBottom: spacing.xl },
  heroTitle: {
    color: colors.textPrimary,
    fontSize: 34,
    lineHeight: 39,
    fontWeight: "900",
    letterSpacing: -0.9,
    textAlign: "center",
  },
  heroSubtitle: {
    ...typography.body,
    color: colors.textSecondary,
    lineHeight: 21,
    marginTop: spacing.sm,
    maxWidth: 340,
    textAlign: "center",
  },
  card: {
    backgroundColor: colors.surface,
    borderRadius: radius.xl,
    padding: spacing.xl,
    borderWidth: 1,
    borderColor: colors.border,
    ...shadow.card,
  },
  cardTitle: { ...typography.title, color: colors.textPrimary },
  cardSubtitle: { ...typography.caption, color: colors.textSecondary, marginTop: 3, marginBottom: spacing.xl },
  form: { width: "100%" },
  label: { ...typography.caption, color: colors.textSecondary, fontWeight: "700", marginBottom: spacing.xs },
  passwordLabel: { marginTop: spacing.md },
  inputShell: {
    minHeight: 52,
    flexDirection: "row",
    alignItems: "center",
    paddingHorizontal: spacing.md,
    borderWidth: 1.5,
    borderColor: colors.border,
    borderRadius: radius.md,
    backgroundColor: colors.background,
  },
  input: { flex: 1, minWidth: 0, paddingHorizontal: spacing.md, paddingVertical: 13, fontSize: 16, color: colors.textPrimary },
  visibilityButton: { width: 32, height: 32, alignItems: "center", justifyContent: "center" },
  recentList: {
    marginTop: spacing.xs,
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: radius.md,
    backgroundColor: colors.surface,
    overflow: "hidden",
  },
  recentRow: { flexDirection: "row", alignItems: "center", paddingRight: spacing.md, borderBottomWidth: 1, borderBottomColor: colors.border },
  recentPick: { flex: 1, minWidth: 0, flexDirection: "row", alignItems: "center", gap: spacing.sm, paddingHorizontal: spacing.md, paddingVertical: 12 },
  recentEmail: { flex: 1, minWidth: 0, fontSize: 15, color: colors.textPrimary },
  errorBanner: {
    flexDirection: "row",
    alignItems: "flex-start",
    marginTop: spacing.md,
    padding: spacing.md,
    borderRadius: radius.md,
    backgroundColor: colors.dangerSoft,
    borderWidth: 1,
    borderColor: colors.dangerBorder,
  },
  errorText: { flex: 1, color: colors.dangerText, marginLeft: spacing.sm, fontSize: 13, lineHeight: 18, fontWeight: "700" },
  submitButton: { marginTop: spacing.xl },
  footerRow: { flexDirection: "row", alignItems: "center", justifyContent: "center", marginTop: spacing.xl },
  footerText: { color: colors.textSecondary, fontSize: 12, fontWeight: "600", marginLeft: 6 },
  copyright: {
    color: colors.textMuted,
    fontSize: 11,
    lineHeight: 16,
    fontWeight: "500",
    textAlign: "center",
    marginTop: spacing.sm,
  },
}));
