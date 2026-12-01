import { useEffect, useRef } from "react";
import { Animated, StyleSheet, View } from "react-native";
import { themed, colors } from "../../theme";

/** A light fill that grows from the left edge of the card it sits in (first child, behind the content) as `percent` rises.
 * The outer view spans the whole card, so 100% reaches the card's right edge whatever its padding is. */
export function ProgressFill({ percent }: { percent: number }) {
  const value = useRef(new Animated.Value(0)).current;

  useEffect(() => {
    Animated.timing(value, { toValue: Math.max(0, Math.min(100, percent)), duration: 800, useNativeDriver: false }).start();
  }, [percent, value]);

  return (
    <View pointerEvents="none" style={StyleSheet.absoluteFill}>
      <Animated.View style={[styles.fill, { width: value.interpolate({ inputRange: [0, 100], outputRange: ["0%", "100%"] }) }]} />
    </View>
  );
}

const styles = themed(() => ({
  fill: { height: "100%", backgroundColor: colors.successSoft },
}));
