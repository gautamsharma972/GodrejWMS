import { useRef, useState, type ReactNode } from "react";
import { Animated, ScrollView, Text, TouchableOpacity, useWindowDimensions, View } from "react-native";
import { colors, radius, spacing, typography, themed } from "../../theme";

export interface PivotTab {
  value: string;
  label: string;
  /** A small number after the title, e.g. how many items the page holds. */
  count?: number;
}

/** Tab titles above a page you swipe sideways: the title of the current page is full strength and the others are greyed out; titles and
 * underline follow your finger, and tapping a title slides to its page. Each page is rendered by `renderPage` at full width, so it can
 * hold its own vertical list. Give it a parent with a height (flex: 1). */
export function PivotPager({ tabs, onChange, renderPage }: {
  tabs: PivotTab[];
  onChange?: (value: string, index: number) => void;
  renderPage: (tab: PivotTab, index: number) => ReactNode;
}) {
  const { width } = useWindowDimensions();
  const [scrollX] = useState(() => new Animated.Value(0));
  const pager = useRef<ScrollView>(null);
  const [height, setHeight] = useState(0);
  const current = useRef(0);
  const cell = width / tabs.length;
  const last = tabs.length - 1;

  const settle = (index: number) => {
    if (index === current.current || index < 0 || index > last) return;
    current.current = index;
    onChange?.(tabs[index].value, index);
  };

  return (
    <View style={styles.flex}>
      <View style={styles.header}>
        <View style={styles.row}>
          {tabs.map((t, i) => (
            <TouchableOpacity
              key={t.value}
              style={{ width: cell }}
              onPress={() => { pager.current?.scrollTo({ x: i * width, animated: true }); settle(i); }}
              accessibilityRole="tab"
              hitSlop={{ top: 8, bottom: 8 }}
            >
              <Animated.Text
                numberOfLines={1}
                adjustsFontSizeToFit
                style={[styles.title, {
                  opacity: scrollX.interpolate({ inputRange: [(i - 1) * width, i * width, (i + 1) * width], outputRange: [0.38, 1, 0.38], extrapolate: "clamp" }),
                }]}
              >
                {t.label}
                {t.count !== undefined ? <Text style={styles.count}>{`  ${t.count}`}</Text> : null}
              </Animated.Text>
            </TouchableOpacity>
          ))}
        </View>
        <Animated.View
          style={[styles.bar, {
            width: cell * 0.5,
            marginLeft: cell * 0.25,
            transform: [{ translateX: scrollX.interpolate({ inputRange: [0, Math.max(1, last * width)], outputRange: [0, last * cell], extrapolate: "clamp" }) }],
          }]}
        />
      </View>
      <Animated.ScrollView
        ref={pager as never}
        horizontal
        pagingEnabled
        bounces={false}
        showsHorizontalScrollIndicator={false}
        scrollEventThrottle={16}
        onLayout={(e) => setHeight(e.nativeEvent.layout.height)}
        onScroll={Animated.event([{ nativeEvent: { contentOffset: { x: scrollX } } }], { useNativeDriver: true })}
        onMomentumScrollEnd={(e) => settle(Math.round(e.nativeEvent.contentOffset.x / width))}
        style={styles.flex}
      >
        {tabs.map((t, i) => (
          <View key={t.value} style={{ width, height: height || undefined }}>{renderPage(t, i)}</View>
        ))}
      </Animated.ScrollView>
    </View>
  );
}

const styles = themed(() => ({
  flex: { flex: 1 },
  header: { backgroundColor: colors.background, paddingTop: spacing.xs },
  row: { flexDirection: "row" },
  title: { fontSize: 15, fontWeight: "800", color: colors.textPrimary, textAlign: "center", paddingVertical: spacing.sm },
  count: { ...typography.caption, fontWeight: "700", color: colors.textSecondary },
  bar: { height: 3, borderRadius: radius.pill, backgroundColor: colors.primary },
}));
