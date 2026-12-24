import { useRouter } from "expo-router";
import { useEffect, useState } from "react";
import { Text, TouchableOpacity, View } from "react-native";
import { getInwardLinks, getPulloutLinks } from "../api/endpoints";
import { useAuth } from "../auth/AuthContext";
import { colors, spacing, typography, themed } from "../theme";
import type { InwardLinkLineDto, PulloutLinkLineDto } from "../types/api";
import { Card } from "./ui/Card";
import { StatusBadge } from "./ui/StatusBadge";

type Props = {
  /** On a GRN: the pull-outs waiting for its materials. */
  inwardId?: number;
  /** On a pull-out: the inward trucks (GRN, vehicle, LR) it waits for. */
  pulloutId?: number;
  /** Change it to reload, for example after Initiate or a put-away. */
  refreshKey?: unknown;
};

/** The two-way GRN <-> pick reference link, the same as the web detail pages. Shows nothing when there is no link. */
export function OrderLinksCard({ inwardId, pulloutId, refreshKey }: Props) {
  const { token } = useAuth();
  const router = useRouter();
  const [inward, setInward] = useState<InwardLinkLineDto[]>([]);
  const [pullout, setPullout] = useState<PulloutLinkLineDto[]>([]);

  useEffect(() => {
    if (!token) return;
    let live = true;
    // A missing link is not an error worth showing: the card simply stays hidden.
    if (inwardId) getInwardLinks(token, inwardId).then((r) => live && setInward(r)).catch(() => live && setInward([]));
    if (pulloutId) getPulloutLinks(token, pulloutId).then((r) => live && setPullout(r)).catch(() => live && setPullout([]));
    return () => {
      live = false;
    };
  }, [token, inwardId, pulloutId, refreshKey]);

  if (inward.length === 0 && pullout.length === 0) return null;

  return (
    <Card style={styles.card}>
      {inward.length > 0 ? (
        <>
          <Text style={styles.title}>Pull-outs waiting for this GRN</Text>
          <Text style={styles.sub}>Put these materials away first.</Text>
          {inward.flatMap((line) =>
            line.pullouts.map((p) => (
              <TouchableOpacity key={`${line.materialNumber}-${p.id}`} style={styles.row} onPress={() => router.push(`/pullout/${p.id}`)} accessibilityRole="link">
                <View style={{ flex: 1 }}>
                  <Text style={styles.ref}>{p.referenceNumber}</Text>
                  <Text style={styles.meta}>
                    {line.materialNumber} · {p.vehicleNumber ?? "no vehicle"}{p.destination ? ` → ${p.destination}` : ""} · {p.shortBoxes.toLocaleString()} short
                  </Text>
                </View>
                <StatusBadge label={p.isPending ? "Pending" : "Loading"} tone={p.isPending ? "info" : "warning"} variant="soft" />
              </TouchableOpacity>
            )),
          )}
        </>
      ) : null}
      {pullout.length > 0 ? (
        <>
          <Text style={styles.title}>Waiting for inward trucks</Text>
          <Text style={styles.sub}>Stock cannot cover these materials yet.</Text>
          {pullout.map((line) =>
            line.inwards.length === 0 ? (
              <View key={line.materialNumber} style={styles.row}>
                <Text style={styles.meta}>{line.materialNumber} · {line.shortBoxes.toLocaleString()} short · no inward truck brings it yet</Text>
              </View>
            ) : (
              line.inwards.map((t) => (
                <TouchableOpacity key={`${line.materialNumber}-${t.id}`} style={styles.row} onPress={() => router.push(`/inward-detail/${t.id}`)} accessibilityRole="link">
                  <View style={{ flex: 1 }}>
                    <Text style={styles.ref}>{t.referenceNumber}</Text>
                    <Text style={styles.meta}>
                      {line.materialNumber} · {line.shortBoxes.toLocaleString()} short · {t.vehicleNumber ?? "no vehicle"} · LR {t.lrNumber ?? "-"}
                    </Text>
                  </View>
                  <StatusBadge label={t.isPending ? "Pending" : "Putting away"} tone={t.isPending ? "info" : "warning"} variant="soft" />
                </TouchableOpacity>
              ))
            ),
          )}
        </>
      ) : null}
    </Card>
  );
}

const styles = themed(() => ({
  card: { marginBottom: spacing.md },
  title: { ...typography.subtitle, color: colors.textPrimary },
  sub: { ...typography.caption, color: colors.textSecondary, marginBottom: spacing.sm },
  row: { flexDirection: "row" as const, alignItems: "center" as const, gap: spacing.sm, paddingVertical: spacing.sm, borderTopWidth: 1, borderTopColor: colors.border },
  ref: { ...typography.body, color: colors.primary, fontWeight: "700" as const },
  meta: { ...typography.caption, color: colors.textSecondary },
}));
