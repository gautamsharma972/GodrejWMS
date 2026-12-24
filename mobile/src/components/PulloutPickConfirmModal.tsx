import { useCallback, useEffect, useMemo, useState } from "react";
import { ScrollView, Switch, Text, TouchableOpacity, View } from "react-native";
import { ApiError } from "../api/client";
import {
  changePulloutPickLocation, confirmPulloutPick, getPalletPosition, getPickerLocationOptions, getPickRemainder, getPulloutPickOptions, getRelocationSuggestions,
} from "../api/endpoints";
import { BarcodeScannerModal } from "./BarcodeScannerModal";
import { AppIcon } from "./ui/AppIcon";
import { Button } from "./ui/Button";
import { FullScreenModal } from "./ui/FullScreenModal";
import { SearchField } from "./ui/SearchField";
import { TextField } from "./ui/TextField";
import { colors, radius, shadow, spacing, typography, themed } from "../theme";
import type { AopLocationOptionDto, ConfirmPickResult, PickRemainderDto, RelocationSuggestionDto } from "../types/api";
import { locationTypeMeta } from "../utils/location";
import { errorPulse, lightTap, successPulse } from "../utils/haptics";

export interface ConfirmablePick {
  pickId: number;
  referenceNumber: string;
  materialNumber: number;
  materialDescription: string;
  locationCode: string;
  mfgMonthLabel: string;
  quantityBoxes: number;
  isVirtual?: boolean;
  /** Set when the pick was already confirmed: it can be edited until the pick-list is confirmed. */
  pickedQuantityBoxes?: number | null;
  moveToPalletPositionId?: number | null;
  moveToLocationCode?: string | null;
  moveQuantityBoxes?: number | null;
  /** The move above was already made in stock (final). It is shown as done; the switch then offers a new move for what is left now. */
  moveApplied?: boolean;
}

interface Props {
  pick: ConfirmablePick | null;
  token: string;
  onClose: () => void;
  onDone: (result: ConfirmPickResult) => void;
}

interface Destination {
  id: number;
  code: string;
}

const boxesLabel = (quantity: number) => `${quantity} ${quantity === 1 ? "box" : "boxes"}`;

/** Big, thumb-friendly +/- control: the quantity is changed with taps, not typed. */
function Stepper({ value, min, max, onChange }: { value: number; min: number; max: number; onChange: (value: number) => void }) {
  const set = (next: number) => {
    lightTap();
    onChange(Math.max(min, Math.min(max, next)));
  };
  return (
    <View style={styles.stepper}>
      <TouchableOpacity style={[styles.stepButton, value <= min && styles.stepButtonDisabled]} onPress={() => set(value - 1)} disabled={value <= min} accessibilityLabel="Decrease quantity">
        <AppIcon name="remove" size={26} color={value <= min ? colors.textMuted : colors.primary} />
      </TouchableOpacity>
      <View style={styles.stepValueWrap}>
        <Text style={styles.stepValue}>{value}</Text>
        <Text style={styles.stepUnit}>{value === 1 ? "BOX" : "BOXES"}</Text>
      </View>
      <TouchableOpacity style={[styles.stepButton, value >= max && styles.stepButtonDisabled]} onPress={() => set(value + 1)} disabled={value >= max} accessibilityLabel="Increase quantity">
        <AppIcon name="add" size={26} color={value >= max ? colors.textMuted : colors.primary} />
      </TouchableOpacity>
    </View>
  );
}

function StepHeader({ number, title, optional = false }: { number: number; title: string; optional?: boolean }) {
  return (
    <View style={styles.stepHeader}>
      <View style={styles.stepNumber}><Text style={styles.stepNumberText}>{number}</Text></View>
      <Text style={styles.stepTitle}>{title}</Text>
      {optional && <Text style={styles.optionalBadge}>OPTIONAL</Text>}
    </View>
  );
}

/** Mobile pick confirmation: scan (or type) the location to verify you are at the right bin, set the quantity actually picked and,
 * when boxes are left at that location, optionally move the remainder to a lower / better location - all confirmed in one go. */
export function PulloutPickConfirmModal({ pick, token, onClose, onDone }: Props) {
  const [qty, setQty] = useState(0);
  const [typedCode, setTypedCode] = useState("");
  const [remainder, setRemainder] = useState<PickRemainderDto | null>(null);
  const [suggestions, setSuggestions] = useState<RelocationSuggestionDto[]>([]);
  const [moveEnabled, setMoveEnabled] = useState(false);
  // "Move the remaining boxes" is optional and stays hidden until the user switches it on.
  const [showMove, setShowMove] = useState(false);
  // Picking from a location other than the allocated one: older stock elsewhere makes that a FIFO override that needs a reason.
  const [fifoReason, setFifoReason] = useState("");
  const [needFifoReason, setNeedFifoReason] = useState(false);
  const [destination, setDestination] = useState<Destination | null>(null);
  const [moveQty, setMoveQty] = useState(0);
  const [destSearch, setDestSearch] = useState("");
  const [locationOptions, setLocationOptions] = useState<AopLocationOptionDto[]>([]);
  const [scanning, setScanning] = useState<"verify" | "destination" | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  // A move that needs a second look (over capacity, another material, storage restriction): nothing was saved; the picker chooses a
  // reason and submits again, or picks another location.
  // The warning belongs to the move it was given for: a different destination, quantity or switch hides it again.
  const moveKey = `${destination?.id ?? 0}|${moveQty}|${qty}|${moveEnabled}`;
  const [warningFor, setWarningFor] = useState<{ text: string; key: string } | null>(null);
  const moveWarning = warningFor && warningFor.key === moveKey ? warningFor.text : null;
  const [reasonChoice, setReasonChoice] = useState("");
  const [reasonText, setReasonText] = useState("");
  const overrideReason = reasonChoice === "Other" ? reasonText.trim() : reasonChoice;

  const planned = pick?.quantityBoxes ?? 0;
  // Boxes left on the shelf after this pick: what is there now plus whatever a short pick hands back.
  const remainingAfter = remainder ? remainder.remainingBoxes + (planned - qty) : 0;

  useEffect(() => {
    if (!pick) return;
    // Resets the sheet for the pick it was opened on (same pattern as the other modals in this app).
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setQty(pick.pickedQuantityBoxes ?? pick.quantityBoxes);
    setTypedCode(pick.locationCode); // defaults to the pick's own location - the picker only edits this if the suggested location is wrong
    setRemainder(null);
    setSuggestions([]);
    // A move already made is done, not a choice to repeat: the switch starts off and only offers a new move for the boxes left now.
    const pendingMove = !pick.moveApplied && !!pick.moveToPalletPositionId;
    setMoveEnabled(pendingMove);
    setShowMove(pendingMove);
    setFifoReason("");
    setNeedFifoReason(false);
    setDestination(pendingMove && pick.moveToPalletPositionId && pick.moveToLocationCode ? { id: pick.moveToPalletPositionId, code: pick.moveToLocationCode } : null);
    setDestSearch("");
    setError(null);
    let cancelled = false;
    getPickRemainder(token, pick.pickId)
      .then((value) => !cancelled && setRemainder(value))
      .catch(() => undefined);
    getPickerLocationOptions(token)
      .then((value) => !cancelled && setLocationOptions(value))
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [pick, token]);

  const destSearchResults = useMemo(() => {
    const needle = destSearch.trim().toUpperCase();
    if (!needle || !pick) return [];
    return locationOptions
      .filter((option) => option.locationCode.toUpperCase() !== pick.locationCode.toUpperCase() && option.locationCode.toUpperCase().includes(needle))
      .slice(0, 20);
  }, [locationOptions, destSearch, pick]);

  // Suggestions for the "verify the location" field - shown only once the picker edits it away
  // from the prefilled, expected location, so a typo or a genuinely different spot is easy to fix.
  const verifySearchResults = useMemo(() => {
    const needle = typedCode.trim().toUpperCase();
    if (!pick || !needle || needle === pick.locationCode.toUpperCase()) return [];
    return locationOptions.filter((option) => option.locationCode.toUpperCase().includes(needle)).slice(0, 20);
  }, [locationOptions, typedCode, pick]);

  // Keep the quantity to move within what is left, and refresh the suggested destinations for it.
  useEffect(() => {
    if (!pick || remainingAfter <= 0) {
      // eslint-disable-next-line react-hooks/set-state-in-effect
      setMoveQty(0);
      setSuggestions([]);
      return;
    }
    // Always defaults to the full remaining amount - the picker can still dial it down with the
    // stepper, but re-opening/editing a pick should never leave a stale smaller amount selected.
    setMoveQty((current) => (current <= 0 || current > remainingAfter ? remainingAfter : current));
    let cancelled = false;
    getRelocationSuggestions(token, pick.pickId, remainingAfter)
      .then((value) => !cancelled && setSuggestions(value))
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [pick, token, remainingAfter]);

  const lookupDestination = useCallback(
    async (code: string) => {
      setError(null);
      try {
        const position = await getPalletPosition(token, code.trim());
        if (position.id === undefined) throw new Error("Location not found.");
        setDestination({ id: position.id, code: position.locationCode });
        setMoveEnabled(true);
        lightTap();
      } catch (err) {
        errorPulse();
        setError(err instanceof ApiError ? err.message : `Location ${code.trim()} was not found.`);
      }
    },
    [token],
  );

  if (!pick) return null;

  const matches = (value: string) => value.trim().toUpperCase() === pick.locationCode.toUpperCase();
  // The location code is editable: a different code means the picker took the boxes from another location, so Submit moves the pick there first.
  const codeChanged = typedCode.trim().length > 0 && !matches(typedCode);

  const submit = async () => {
    setSubmitting(true);
    setError(null);
    try {
      let pickId = pick.pickId;
      let moveRemaining: { destinationPalletPositionId: number; quantityBoxes: number } | null =
        qty > 0 && showMove && moveEnabled && destination && moveQty > 0
          ? { destinationPalletPositionId: destination.id, quantityBoxes: moveQty }
          : null;

      if (codeChanged) {
        const wanted = typedCode.trim().toUpperCase();
        const options = await getPulloutPickOptions(token, {
          referenceNumber: pick.referenceNumber,
          materialNumber: pick.materialNumber,
          currentLocationCode: pick.locationCode,
          mfgMonthLabel: pick.mfgMonthLabel,
        });
        const option = options.find((o) => !o.isCurrent && o.locationCode.toUpperCase() === wanted);
        if (!option) {
          throw new Error(`${typedCode.trim()} does not hold this material, so the pick cannot be taken from there. Check the code, or restore ${pick.locationCode}.`);
        }

        if (option.breaksFifo && fifoReason.trim().length === 0) {
          setNeedFifoReason(true);
          throw new Error(`Older stock of this material is available elsewhere, so picking from ${option.locationCode} skips FIFO. Enter a reason below and submit again.`);
        }

        const quantity = Math.min(planned, option.availableBoxes);
        const changed = await changePulloutPickLocation(token, {
          referenceNumber: pick.referenceNumber,
          materialNumber: pick.materialNumber,
          currentLocationCode: pick.locationCode,
          mfgMonthLabel: pick.mfgMonthLabel,
          sources: [{ palletPositionId: option.palletPositionId, mfgMonthLabel: option.mfgMonthLabel, quantityBoxes: quantity }],
          reason: option.breaksFifo ? fifoReason.trim() : "",
        });
        const moved = changed.lines
          .filter((line) => line.materialNumber === pick.materialNumber)
          .flatMap((line) => line.picks)
          .find((p) => p.pickId && p.locationCode.toUpperCase() === option.locationCode.toUpperCase() && p.mfgMonthLabel === option.mfgMonthLabel);
        if (!moved?.pickId) {
          throw new Error(`The pick was moved to ${option.locationCode}. Close this sheet and open the pick again to submit it.`);
        }

        pickId = moved.pickId;
        moveRemaining = null; // the remainder of the original location no longer applies
      }

      const acknowledge = moveWarning !== null && moveRemaining !== null;
      const result = await confirmPulloutPick(token, pickId, {
        pickedQuantityBoxes: qty,
        moveRemaining,
        moveIsNew: moveRemaining !== null,
        acknowledgeWarning: acknowledge,
        overrideReason: acknowledge ? overrideReason : null,
      });
      if (result.warning) {
        errorPulse();
        setWarningFor({ text: result.warning, key: moveKey });
        return;
      }
      successPulse();
      onDone(result);
    } catch (err) {
      errorPulse();
      setError(err instanceof ApiError || err instanceof Error ? err.message : "The pick could not be confirmed.");
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <FullScreenModal visible title="Submit Pick" onClose={onClose}>
      <ScrollView style={styles.scroll} contentContainerStyle={styles.content} keyboardShouldPersistTaps="handled" showsVerticalScrollIndicator={false}>
        <View style={styles.hero}>
          <View style={styles.heroTop}>
            <View style={styles.heroIcon}><AppIcon name="cube-outline" size={22} color={colors.primary} /></View>
            <View style={styles.heroLocationWrap}>
              <Text style={styles.heroLabel}>PICK FROM</Text>
              <View style={styles.heroLocationRow}>
                <Text style={styles.heroLocation}>{pick.locationCode}</Text>
                {pick.isVirtual && <Text style={styles.virtualBadge}>VIRTUAL</Text>}
              </View>
            </View>
          </View>
          <View style={styles.heroDivider} />
          <Text style={styles.heroMaterialNumber}>{pick.materialNumber}</Text>
          <Text style={styles.heroMaterial}>{pick.materialDescription}</Text>
          <View style={styles.heroMetaRow}>
            <View style={styles.metaPill}><Text style={styles.metaPillLabel}>PKM</Text><Text style={styles.metaPillValue}>{pick.mfgMonthLabel}</Text></View>
            <View style={styles.metaPill}><Text style={styles.metaPillValue}>{boxesLabel(planned)} allocated</Text></View>
          </View>
        </View>

        {error && <Text style={styles.error}>{error}</Text>}

        <View style={styles.sectionCard}>
          <StepHeader number={1} title="Pick location" />
          <Button title="Scan location" size="lg" onPress={() => setScanning("verify")} icon={<AppIcon name="scan-outline" size={22} color={colors.textOnPrimary} />} />
          <View style={styles.orRow}><View style={styles.orLine} /><Text style={styles.orText}>OR ENTER CODE</Text><View style={styles.orLine} /></View>
          <TextField
            label="Location code"
            value={typedCode}
            onChangeText={(text) => { setTypedCode(text); setNeedFifoReason(false); setError(null); }}
            autoCapitalize="characters"
            autoCorrect={false}
            size="lg"
            placeholder={pick.locationCode}
          />
          {verifySearchResults.length > 0 && (
            <View style={styles.destSearchResults}>
              {verifySearchResults.map((option, index) => (
                <TouchableOpacity
                  key={option.id}
                  style={[styles.destSearchRow, index === verifySearchResults.length - 1 && styles.destSearchRowLast]}
                  onPress={() => {
                    setTypedCode(option.locationCode);
                    lightTap();
                  }}
                >
                  <Text style={styles.destSearchRowText}>{option.locationCode}</Text>
                  <AppIcon name="chevron-forward" size={16} color={colors.textMuted} />
                </TouchableOpacity>
              ))}
            </View>
          )}
          {codeChanged && (
            <View style={styles.hintBox}><AppIcon name="information-circle-outline" size={18} color={colors.info} /><Text style={styles.hint}>
              This pick will be taken from {typedCode.trim().toUpperCase()} instead of {pick.locationCode} when you submit (same rules as Change location).
            </Text></View>
          )}
          {codeChanged && needFifoReason && (
            <TextField label="Reason for skipping older stock (FIFO)" value={fifoReason} onChangeText={setFifoReason} placeholder="Required" maxLength={250} />
          )}
        </View>

        <View style={styles.sectionCard}>
          <StepHeader number={2} title="Quantity picked" />
          <Stepper value={qty} min={0} max={planned + (remainder?.remainingBoxes ?? 0)} onChange={setQty} />
          {qty > planned && (
            <View style={styles.hintBox}><AppIcon name="information-circle-outline" size={18} color={colors.info} /><Text style={styles.hint}>
              {boxesLabel(qty - planned)} extra {qty - planned === 1 ? "is" : "are"} taken from the stock still at {pick.locationCode} as soon as you submit this pick. Use Change location to take more from another location.
            </Text></View>
          )}
          {qty === 0 && (
            <View style={styles.hintBox}><AppIcon name="information-circle-outline" size={18} color={colors.info} /><Text style={styles.hint}>Nothing picked: all {boxesLabel(planned)} go back to stock at {pick.locationCode} as soon as you submit this pick. Use this when the material is not available yet (for example still on the inward vehicle) so it is skipped for loading.</Text></View>
          )}
          {qty > 0 && qty < planned && (
            <View style={styles.hintBox}><AppIcon name="information-circle-outline" size={18} color={colors.info} /><Text style={styles.hint}>{boxesLabel(planned - qty)} not found {planned - qty === 1 ? "goes" : "go"} back to stock at {pick.locationCode} as soon as you submit this pick.</Text></View>
          )}
        </View>

        {pick.moveApplied && pick.moveToLocationCode && (pick.moveQuantityBoxes ?? 0) > 0 && (
          <View style={styles.hintBox}>
            <AppIcon name="checkmark-circle-outline" size={18} color={colors.info} />
            <Text style={styles.hint}>
              Already moved: {boxesLabel(pick.moveQuantityBoxes ?? 0)} to {pick.moveToLocationCode}. That move is done and stays as it is.
            </Text>
          </View>
        )}

        {remainingAfter > 0 && !codeChanged && (
          <View style={styles.sectionCard}>
            <View style={styles.switchRow}>
              <View style={styles.switchCopy}>
                <Text style={styles.switchTitle}>Move the remaining {boxesLabel(remainingAfter)}?</Text>
                <Text style={styles.switchIntro}>
                  Optional. Off: {remainingAfter === 1 ? "it stays" : "they stay"} at {pick.locationCode}. On: the boxes move as soon as you submit this pick.
                </Text>
              </View>
              <Switch
                value={showMove}
                onValueChange={(value) => {
                  lightTap();
                  setShowMove(value);
                  if (!value) {
                    setMoveEnabled(false);
                    setDestination(null);
                  }
                }}
                trackColor={{ false: colors.borderStrong, true: colors.primary }}
                accessibilityLabel="Move the remaining boxes"
              />
            </View>

            {showMove && (
              <>
            {suggestions.map((suggestion) => (
              <TouchableOpacity
                key={suggestion.palletPositionId}
                style={[styles.choice, moveEnabled && destination?.id === suggestion.palletPositionId && styles.choiceActive]}
                onPress={() => {
                  lightTap();
                  setDestination({ id: suggestion.palletPositionId, code: suggestion.locationCode });
                  setMoveEnabled(true);
                }}
              >
                <View style={[styles.choiceIcon, moveEnabled && destination?.id === suggestion.palletPositionId && styles.choiceIconActive]}><AppIcon name="arrow-forward" size={20} color={moveEnabled && destination?.id === suggestion.palletPositionId ? colors.primary : colors.textSecondary} /></View>
                <View style={styles.choiceCopy}><Text style={styles.choiceTitle}>{suggestion.locationCode}{suggestion.isVirtual ? "  (virtual)" : ""}</Text><Text style={styles.choiceMeta}>{suggestion.reason}</Text>{locationTypeMeta(suggestion.locationTypeName, suggestion.maxPallets, suggestion.palletsUsed) !== "" && <Text style={styles.choiceMeta}>{locationTypeMeta(suggestion.locationTypeName, suggestion.maxPallets, suggestion.palletsUsed)}</Text>}</View>
                <AppIcon name={moveEnabled && destination?.id === suggestion.palletPositionId ? "checkmark-circle" : "ellipse-outline"} size={22} color={moveEnabled && destination?.id === suggestion.palletPositionId ? colors.primary : colors.borderStrong} />
              </TouchableOpacity>
            ))}

            <View style={styles.otherDestination}>
            <Text style={styles.otherDestinationTitle}>Another destination</Text>
            <Button title="Scan another location" variant="outline" size="lg" onPress={() => setScanning("destination")} icon={<AppIcon name="scan-outline" size={20} color={colors.primary} />} />
            <Text style={styles.orDestinationLabel}>Or search for a location</Text>
            <SearchField placeholder="Search location" value={destSearch} onChangeText={setDestSearch} autoCapitalize="characters" autoCorrect={false} />
            {destSearch.trim().length > 0 && (
              destSearchResults.length === 0 ? (
                <Text style={styles.destSearchEmpty}>No location matches &ldquo;{destSearch}&rdquo;.</Text>
              ) : (
                <View style={styles.destSearchResults}>
                  {destSearchResults.map((option, index) => (
                    <TouchableOpacity
                      key={option.id}
                      style={[styles.destSearchRow, index === destSearchResults.length - 1 && styles.destSearchRowLast]}
                      onPress={() => {
                        setDestination({ id: option.id, code: option.locationCode });
                        setMoveEnabled(true);
                        setDestSearch("");
                        lightTap();
                      }}
                    >
                      <Text style={styles.destSearchRowText}>{option.locationCode}</Text>
                      <AppIcon name="chevron-forward" size={16} color={colors.textMuted} />
                    </TouchableOpacity>
                  ))}
                </View>
              )
            )}
            </View>

            {moveEnabled && destination && (
              <View style={styles.moveBox}>
                <Text style={styles.moveEyebrow}>MOVE QUANTITY</Text>
                <Text style={styles.moveTitle}>Moving to {destination.code}</Text>
                <Stepper value={moveQty} min={1} max={remainingAfter} onChange={setMoveQty} />
              </View>
            )}
              </>
            )}
          </View>
        )}
      </ScrollView>

      <View style={styles.footer}>
        <View style={styles.footerSummary}>
          <Text style={styles.footerSummaryLabel}>Ready to confirm</Text>
          <Text style={styles.footerSummaryValue}>{boxesLabel(qty)}</Text>
        </View>
        {moveWarning && (
          <View style={styles.warningBox}>
            <View style={styles.warningHead}>
              <AppIcon name="warning-outline" size={18} color={colors.warningText} />
              <Text style={styles.warningText}>{moveWarning}</Text>
            </View>
            <Text style={styles.warningLabel}>Reason for moving anyway</Text>
            <View style={styles.reasonRow}>
              {["Location has room physically", "Boxes are smaller than the master size", "Supervisor approved", "Other"].map((option) => (
                <TouchableOpacity
                  key={option}
                  onPress={() => { lightTap(); setReasonChoice(option); }}
                  style={[styles.reasonChip, reasonChoice === option && styles.reasonChipOn]}
                  accessibilityRole="button"
                  accessibilityState={{ selected: reasonChoice === option }}
                >
                  <Text style={[styles.reasonChipText, reasonChoice === option && styles.reasonChipTextOn]}>{option}</Text>
                </TouchableOpacity>
              ))}
            </View>
            {reasonChoice === "Other" && (
              <TextField label="Reason" value={reasonText} onChangeText={setReasonText} placeholder="Type the reason" maxLength={200} />
            )}
            <Text style={styles.warningHint}>Submit again to move the boxes with this reason, or choose another location.</Text>
          </View>
        )}
        <Button
          title={moveWarning ? "Submit again" : qty === 0 ? "Submit · nothing picked (skip)" : `Submit pick · ${boxesLabel(qty)}`}
          size="lg"
          loading={submitting}
          disabled={moveWarning !== null && overrideReason.length === 0}
          onPress={submit}
          icon={<AppIcon name={moveWarning ? "warning-outline" : "checkmark-circle-outline"} size={22} color={colors.textOnPrimary} />}
        />
        {showMove && moveEnabled && destination && moveQty > 0 && remainingAfter > 0 && !codeChanged && (
          <Text style={styles.footerHint}>{boxesLabel(moveQty)} move to {destination.code} as soon as you submit this pick. The move is final.</Text>
        )}
      </View>

      <BarcodeScannerModal
        visible={scanning !== null}
        title={scanning === "verify" ? "Scan the pick location" : "Scan the destination location"}
        onClose={() => setScanning(null)}
        onScan={(value) => {
          if (scanning === "verify") {
            setError(null);
            setTypedCode(value.trim().toUpperCase());
            setScanning(null);
            return true;
          }
          setScanning(null);
          void lookupDestination(value);
          return true;
        }}
      />
    </FullScreenModal>
  );
}

const styles = themed(() => ({
  warningBox: { backgroundColor: colors.warningSoft, borderRadius: radius.lg, padding: spacing.md, marginBottom: spacing.md, gap: spacing.sm },
  warningHead: { flexDirection: "row", gap: spacing.sm, alignItems: "flex-start" },
  warningText: { ...typography.body, color: colors.warningText, flex: 1, fontWeight: "700" },
  warningLabel: { ...typography.caption, color: colors.textSecondary, fontWeight: "700" },
  warningHint: { ...typography.caption, color: colors.textSecondary },
  reasonRow: { flexDirection: "row", flexWrap: "wrap", gap: 6 },
  reasonChip: { paddingHorizontal: 10, paddingVertical: 6, borderRadius: 14, borderWidth: 1, borderColor: colors.border, backgroundColor: colors.surface },
  reasonChipOn: { backgroundColor: colors.primary, borderColor: colors.primary },
  reasonChipText: { ...typography.caption, color: colors.textPrimary, fontWeight: "700" },
  reasonChipTextOn: { color: "#fff" },
  switchRow: { flexDirection: "row", alignItems: "center", gap: spacing.md },
  switchCopy: { flex: 1 },
  // Stand-alone title + helper text beside the switch (the step styles are made for a row next to the step number).
  switchTitle: { ...typography.subtitle, color: colors.textPrimary },
  switchIntro: { ...typography.caption, color: colors.textSecondary, lineHeight: 18, marginTop: spacing.xs },
  scroll: { flex: 1, marginHorizontal: -spacing.lg },
  content: { paddingHorizontal: spacing.lg, paddingTop: spacing.xs, paddingBottom: spacing.xl },
  hero: { backgroundColor: colors.primarySoft, borderWidth: 1, borderColor: colors.primaryBorder, borderRadius: radius.xl, padding: spacing.md, marginBottom: spacing.md },
  heroTop: { flexDirection: "row", alignItems: "center" },
  heroIcon: { width: 42, height: 42, borderRadius: radius.md, backgroundColor: colors.surface, alignItems: "center", justifyContent: "center", marginRight: spacing.md },
  heroLocationWrap: { flex: 1 },
  heroLabel: { ...typography.label, color: colors.primaryLink, letterSpacing: 0.8 },
  heroLocationRow: { flexDirection: "row", alignItems: "center", marginTop: 1 },
  heroLocation: { fontSize: 29, lineHeight: 34, fontWeight: "800", color: colors.textPrimary, letterSpacing: -0.5 },
  virtualBadge: { ...typography.caption, color: colors.primaryText, fontWeight: "800", backgroundColor: colors.surface, borderRadius: radius.pill, paddingHorizontal: spacing.sm, paddingVertical: 3, marginLeft: spacing.sm },
  heroDivider: { height: 1, backgroundColor: colors.primaryBorder, marginVertical: spacing.sm },
  heroMaterialNumber: { ...typography.bodyStrong, color: colors.textPrimary },
  heroMaterial: { ...typography.body, color: colors.textSecondary, marginTop: 2, lineHeight: 19 },
  heroMetaRow: { flexDirection: "row", flexWrap: "wrap", marginTop: spacing.sm, gap: spacing.sm },
  metaPill: { flexDirection: "row", alignItems: "center", backgroundColor: colors.surface, borderRadius: radius.pill, paddingHorizontal: spacing.md, paddingVertical: 6 },
  metaPillLabel: { ...typography.caption, color: colors.textMuted, fontWeight: "700", marginRight: spacing.xs },
  metaPillValue: { ...typography.caption, color: colors.textPrimary, fontWeight: "700" },
  error: { backgroundColor: colors.dangerSoft, color: colors.dangerText, borderRadius: radius.md, padding: spacing.md, fontWeight: "700", marginBottom: spacing.md },
  sectionCard: { backgroundColor: colors.surface, borderWidth: 1, borderColor: colors.border, borderRadius: radius.lg, padding: spacing.md, marginBottom: spacing.md, ...shadow.card },
  stepHeader: { flexDirection: "row", alignItems: "center", marginBottom: spacing.md },
  stepNumber: { width: 28, height: 28, borderRadius: radius.pill, alignItems: "center", justifyContent: "center", backgroundColor: colors.primary },
  stepNumberText: { ...typography.label, color: colors.textOnPrimary, fontSize: 13 },
  stepTitle: { ...typography.subtitle, color: colors.textPrimary, flex: 1, marginLeft: spacing.sm },
  optionalBadge: { ...typography.caption, color: colors.textSecondary, fontWeight: "800", backgroundColor: colors.neutralSoft, borderRadius: radius.pill, paddingHorizontal: spacing.sm, paddingVertical: 5 },
  orRow: { flexDirection: "row", alignItems: "center", marginVertical: spacing.sm },
  orLine: { flex: 1, height: 1, backgroundColor: colors.border },
  orText: { ...typography.caption, color: colors.textMuted, fontWeight: "800", marginHorizontal: spacing.sm },
  okRow: { flexDirection: "row", alignItems: "center", backgroundColor: colors.successSoft, borderRadius: radius.md, padding: spacing.md },
  okIcon: { width: 34, height: 34, borderRadius: radius.pill, backgroundColor: colors.success, alignItems: "center", justifyContent: "center", marginRight: spacing.md },
  okLabel: { ...typography.caption, color: colors.successText, fontWeight: "800" },
  okText: { color: colors.successText, fontWeight: "700", marginTop: 1 },
  skip: { alignSelf: "center", paddingHorizontal: spacing.md, paddingTop: spacing.md, paddingBottom: spacing.xs, minHeight: 40, justifyContent: "center" },
  skipText: { ...typography.caption, color: colors.textSecondary, fontWeight: "700" },
  stepper: { flexDirection: "row", alignItems: "center", justifyContent: "space-between" },
  stepButton: { width: 58, height: 58, borderRadius: radius.lg, backgroundColor: colors.primarySoft, borderWidth: 1, borderColor: colors.primaryBorder, alignItems: "center", justifyContent: "center" },
  stepButtonDisabled: { opacity: 0.5 },
  stepValueWrap: { minWidth: 100, alignItems: "center" },
  stepValue: { fontSize: 36, fontWeight: "800", color: colors.textPrimary, textAlign: "center", lineHeight: 40 },
  stepUnit: { ...typography.caption, color: colors.textMuted, fontWeight: "800", letterSpacing: 0.8 },
  hintBox: { flexDirection: "row", alignItems: "flex-start", backgroundColor: colors.infoSoft, borderRadius: radius.md, padding: spacing.md, marginTop: spacing.md },
  hint: { ...typography.caption, color: colors.infoText, flex: 1, marginLeft: spacing.sm, lineHeight: 17 },
  sectionIntro: { ...typography.caption, color: colors.textSecondary, lineHeight: 18, marginTop: -spacing.sm, marginBottom: spacing.md },
  choice: { minHeight: 66, flexDirection: "row", alignItems: "center", borderWidth: 1.5, borderColor: colors.border, borderRadius: radius.md, padding: spacing.md, marginBottom: spacing.sm, backgroundColor: colors.surface },
  choiceActive: { borderColor: colors.primary, backgroundColor: colors.primarySoft },
  choiceIcon: { width: 36, height: 36, borderRadius: radius.sm, backgroundColor: colors.neutralSoft, alignItems: "center", justifyContent: "center", marginRight: spacing.md },
  choiceIconActive: { backgroundColor: colors.surface },
  choiceCopy: { flex: 1, paddingRight: spacing.sm },
  choiceTitle: { ...typography.bodyStrong, color: colors.textPrimary },
  choiceMeta: { ...typography.caption, color: colors.textSecondary, marginTop: 2 },
  otherDestination: { marginTop: spacing.sm, paddingTop: spacing.md, borderTopWidth: 1, borderTopColor: colors.border },
  otherDestinationTitle: { ...typography.label, color: colors.textSecondary, marginBottom: spacing.sm },
  orDestinationLabel: { ...typography.caption, color: colors.textSecondary, fontWeight: "700", marginTop: spacing.md, marginBottom: spacing.sm },
  destSearchResults: { borderWidth: 1, borderColor: colors.border, borderRadius: radius.md, overflow: "hidden", marginBottom: spacing.md },
  destSearchRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between", paddingHorizontal: spacing.md, paddingVertical: spacing.md, borderBottomWidth: 1, borderBottomColor: colors.border },
  destSearchRowLast: { borderBottomWidth: 0 },
  destSearchRowText: { ...typography.bodyStrong, color: colors.textPrimary },
  destSearchEmpty: { ...typography.caption, color: colors.textMuted, textAlign: "center", paddingVertical: spacing.md },
  moveBox: { backgroundColor: colors.primarySoft, borderWidth: 1, borderColor: colors.primaryBorder, borderRadius: radius.md, padding: spacing.md, marginTop: spacing.md },
  moveEyebrow: { ...typography.caption, color: colors.primaryLink, fontWeight: "800", letterSpacing: 0.6 },
  moveTitle: { ...typography.bodyStrong, color: colors.textPrimary, marginTop: 2, marginBottom: spacing.md },
  footer: { marginHorizontal: -spacing.lg, paddingHorizontal: spacing.lg, paddingTop: spacing.md, paddingBottom: spacing.xs, borderTopWidth: 1, borderTopColor: colors.border, backgroundColor: colors.surface, ...shadow.raised },
  footerSummary: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", marginBottom: spacing.sm },
  footerSummaryLabel: { ...typography.caption, color: colors.textSecondary, fontWeight: "700" },
  footerSummaryValue: { ...typography.bodyStrong, color: colors.textPrimary },
  footerHint: { ...typography.caption, color: colors.textMuted, textAlign: "center", marginTop: spacing.xs },
}));
