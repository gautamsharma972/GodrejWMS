import { useState } from "react";
import { Text, TouchableOpacity, View } from "react-native";
import { colors, radius, spacing, typography, themed } from "../../theme";
import { BottomSheet } from "./BottomSheet";

const MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
const pad = (n: number) => String(n).padStart(2, "0");

export function formatDate(value: string): string {
  const [year, month, day] = value.split("-").map(Number);
  return `${pad(day)} ${MONTHS[month - 1]} ${year}`;
}

/** A date ("yyyy-MM-dd") chosen from a month calendar. */
export function DateField({ label, value, onChange }: { label: string; value: string | undefined; onChange: (value: string) => void }) {
  const [open, setOpen] = useState(false);
  const [shown, setShown] = useState({ year: 2000, month: 0 });

  const show = () => {
    const date = value ? new Date(`${value}T00:00:00`) : new Date();
    setShown({ year: date.getFullYear(), month: date.getMonth() });
    setOpen(true);
  };
  const move = (months: number) => {
    const date = new Date(shown.year, shown.month + months, 1);
    setShown({ year: date.getFullYear(), month: date.getMonth() });
  };

  const blanks = new Date(shown.year, shown.month, 1).getDay();
  const days = new Date(shown.year, shown.month + 1, 0).getDate();
  const cells = [...Array<null>(blanks).fill(null), ...Array.from({ length: days }, (_, i) => i + 1)];

  return (
    <View style={styles.field}>
      <Text style={styles.label}>{label}</Text>
      <TouchableOpacity style={styles.input} onPress={show} accessibilityRole="button" accessibilityLabel={label}>
        <Text style={styles.inputText}>{value ? formatDate(value) : "Select"}</Text>
      </TouchableOpacity>
      <BottomSheet visible={open} title={label} onClose={() => setOpen(false)} maxHeightPercent={80} scrollContent>
        <View style={styles.nav}>
          <TouchableOpacity onPress={() => move(-12)} hitSlop={10}><Text style={styles.arrow}>«</Text></TouchableOpacity>
          <TouchableOpacity onPress={() => move(-1)} hitSlop={10}><Text style={styles.arrow}>‹</Text></TouchableOpacity>
          <Text style={styles.month}>{MONTHS[shown.month]} {shown.year}</Text>
          <TouchableOpacity onPress={() => move(1)} hitSlop={10}><Text style={styles.arrow}>›</Text></TouchableOpacity>
          <TouchableOpacity onPress={() => move(12)} hitSlop={10}><Text style={styles.arrow}>»</Text></TouchableOpacity>
        </View>
        <View style={styles.grid}>
          {["Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"].map((d) => <Text key={d} style={[styles.cell, styles.weekday]}>{d}</Text>)}
          {cells.map((day, index) => {
            if (day === null) return <View key={`blank-${index}`} style={styles.cell} />;
            const date = `${shown.year}-${pad(shown.month + 1)}-${pad(day)}`;
            const selected = date === value;
            return (
              <TouchableOpacity
                key={date}
                style={styles.cell}
                onPress={() => {
                  onChange(date);
                  setOpen(false);
                }}
              >
                <Text style={[styles.day, selected && styles.daySelected]}>{day}</Text>
              </TouchableOpacity>
            );
          })}
        </View>
      </BottomSheet>
    </View>
  );
}

const styles = themed(() => ({
  field: { flex: 1 },
  label: { ...typography.caption, color: colors.textSecondary, marginBottom: 2 },
  input: { backgroundColor: colors.surface, borderWidth: 1, borderColor: colors.border, borderRadius: radius.md, padding: spacing.md },
  inputText: { ...typography.bodyStrong, color: colors.textPrimary },
  nav: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", marginBottom: spacing.md },
  arrow: { fontSize: 24, color: colors.primaryLink, paddingHorizontal: spacing.md },
  month: { ...typography.subtitle, color: colors.textPrimary },
  grid: { flexDirection: "row", flexWrap: "wrap" },
  cell: { width: `${100 / 7}%`, alignItems: "center", paddingVertical: 4 },
  weekday: { ...typography.caption, color: colors.textMuted, textAlign: "center" },
  day: { ...typography.body, color: colors.textPrimary, width: 36, height: 36, lineHeight: 36, textAlign: "center", borderRadius: 18, overflow: "hidden" },
  daySelected: { backgroundColor: colors.primary, color: colors.textOnPrimary, fontWeight: "800" },
}));
