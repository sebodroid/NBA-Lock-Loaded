import { Skeleton } from '@/components/ui/skeleton'
import { Card, CardContent } from '@/components/ui/card'
import { useAccuracy, type AccuracyBucket, type AccuracySlice } from '@/api/accuracy'

// Sign carries the meaning (not color alone); color just reinforces it.
function profitClass(units: number): string {
  if (units > 0) return 'text-green-600 dark:text-green-400'
  if (units < 0) return 'text-red-600 dark:text-red-400'
  return 'text-muted-foreground'
}

function formatUnits(units: number): string {
  return `${units > 0 ? '+' : ''}${units.toFixed(2)}u`
}

function SliceTable({ title, slices }: { title: string; slices: AccuracySlice[] }) {
  if (slices.length === 0) return null
  return (
    <Card className="mt-4">
      <CardContent className="p-4">
        <p className="text-[10px] font-medium text-muted-foreground uppercase tracking-wider mb-2">{title}</p>
        <table className="w-full text-xs">
          <thead>
            <tr className="text-muted-foreground">
              <th className="text-left font-medium pb-1"></th>
              <th className="text-right font-medium pb-1">Record</th>
              <th className="text-right font-medium pb-1">Hit %</th>
              <th className="text-right font-medium pb-1">Profit</th>
              <th className="text-right font-medium pb-1">ROI</th>
            </tr>
          </thead>
          <tbody>
            {slices.map(s => (
              <tr key={s.label} className="border-t border-border/50">
                <td className="py-1">{s.label}</td>
                <td className="py-1 text-right tabular-nums">{s.hits}-{s.graded - s.hits}</td>
                <td className="py-1 text-right tabular-nums">{s.hitRatePct ?? '–'}{s.hitRatePct !== null && '%'}</td>
                <td className={`py-1 text-right tabular-nums font-medium ${profitClass(s.units)}`}
                    title={`Over ${s.priced} picks with a known price`}>
                  {s.priced > 0 ? formatUnits(s.units) : '–'}
                </td>
                <td className={`py-1 text-right tabular-nums ${profitClass(s.units)}`}>
                  {s.roiPct !== null ? `${s.roiPct > 0 ? '+' : ''}${s.roiPct}%` : '–'}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </CardContent>
    </Card>
  )
}

// Calibration color is NOT the same rule as AtsCell's 50%-midpoint green/red — every
// bucket here starts at 65%+ by construction (nothing weaker ever gets snapshotted), so
// a 50%-centered rule would paint everything green regardless of whether the bucket
// actually hits what its own label promises. This compares the bucket's real hit rate
// against its own lower bound instead — that's the actual question being asked here.
function calibrationStyle(bucket: AccuracyBucket): string {
  if (bucket.hitRatePct === null) return 'text-muted-foreground'
  const lo = parseInt(bucket.range, 10)
  const gap = bucket.hitRatePct - lo
  if (gap >= 0) return 'text-green-600 dark:text-green-400'
  if (gap >= -10) return 'text-yellow-600 dark:text-yellow-400'
  return 'text-red-600 dark:text-red-400'
}

function BucketBar({ bucket }: { bucket: AccuracyBucket }) {
  const lo = parseInt(bucket.range, 10)
  const widthPct = bucket.hitRatePct ?? 0

  return (
    <div className="space-y-1">
      <div className="flex items-baseline justify-between text-sm">
        <span className="font-medium">{bucket.range} called</span>
        <span className={`font-semibold tabular-nums ${calibrationStyle(bucket)}`}>
          {bucket.hitRatePct !== null ? `${bucket.hitRatePct}% actual` : 'not enough graded yet'}
        </span>
      </div>
      <div
        className="h-2 rounded-full bg-muted overflow-hidden relative"
        title={`${bucket.hits} of ${bucket.graded} graded picks hit`}
      >
        {/* Target zone: where the bar SHOULD end up if this bucket is honest */}
        <div
          className="absolute inset-y-0 bg-foreground/10"
          style={{ left: `${lo}%`, right: 0 }}
        />
        <div
          className="h-full rounded-full bg-primary transition-all"
          style={{ width: `${Math.min(widthPct, 100)}%` }}
        />
      </div>
      <p className="text-[11px] text-muted-foreground">
        {bucket.graded} graded{bucket.graded > 0 && ` · ${bucket.hits} hit`}
      </p>
    </div>
  )
}

export function AccuracyPage() {
  const { data, isLoading, isError } = useAccuracy()

  return (
    <div className="max-w-lg">
      <p className="text-sm text-muted-foreground mb-4">
        Every Hot Bets pick gets recorded the moment it first qualifies — before the
        outcome is known — then graded automatically once the game ends. This is the
        honest check on whether the confidence numbers mean anything: if the "85-95%"
        bucket isn't actually landing somewhere around 85-95%, that's the thresholds
        being wrong, not bad luck. Early on, every bucket will have too few graded picks
        to mean much — this gets more trustworthy every week.
      </p>

      {isLoading && (
        <div className="space-y-3">
          {[0, 1, 2].map(i => <Skeleton key={i} className="h-16 w-full" />)}
        </div>
      )}

      {isError && <p className="text-sm text-muted-foreground italic">Could not load accuracy data.</p>}

      {data && (
        <>
          <Card className="mb-4">
            <CardContent className="p-4 grid grid-cols-2 sm:grid-cols-4 gap-3 text-center">
              <div>
                <p className="text-2xl font-bold">{data.overallHitRatePct ?? '–'}{data.overallHitRatePct !== null && '%'}</p>
                <p className="text-[11px] text-muted-foreground">Overall hit rate</p>
              </div>
              <div title={`1 unit risked per pick, over ${data.pricedSnapshots} picks with a known price`}>
                <p className={`text-2xl font-bold ${profitClass(data.units)}`}>
                  {data.pricedSnapshots > 0 ? formatUnits(data.units) : '–'}
                </p>
                <p className="text-[11px] text-muted-foreground">
                  Profit{data.roiPct !== null && ` · ${data.roiPct > 0 ? '+' : ''}${data.roiPct}% ROI`}
                </p>
              </div>
              <div>
                <p className="text-2xl font-bold">{data.gradedSnapshots}</p>
                <p className="text-[11px] text-muted-foreground">Graded picks</p>
              </div>
              <div>
                <p className="text-2xl font-bold">{data.pendingSnapshots}</p>
                <p className="text-[11px] text-muted-foreground">Still pending</p>
              </div>
            </CardContent>
          </Card>

          {data.beatClose + data.lostClose + data.evenClose > 0 && (() => {
            const decided = data.beatClose + data.lostClose
            const beatPct = decided > 0 ? Math.round((100 * data.beatClose) / decided) : null
            return (
              <Card className="mb-4">
                <CardContent className="p-4">
                  <div className="flex items-baseline justify-between">
                    <p className="text-sm font-medium">Beat the closing line</p>
                    <p className={`text-xl font-bold tabular-nums ${
                      beatPct === null ? '' : beatPct >= 50 ? 'text-green-600 dark:text-green-400' : 'text-red-600 dark:text-red-400'
                    }`}>
                      {beatPct !== null ? `${beatPct}%` : '–'}
                    </p>
                  </div>
                  <p className="text-[11px] text-muted-foreground mt-1">
                    {data.beatClose} beat · {data.lostClose} lost · {data.evenClose} no move. Did the line move
                    toward our pick by kickoff? Pros track this over win/loss because it shows a real
                    edge much sooner — consistently beating the close (above 50%) is the strongest early
                    sign the picks are sharp.
                  </p>
                </CardContent>
              </Card>
            )
          })()}

          {data.totalSnapshots === 0 ? (
            <p className="text-sm text-muted-foreground italic">
              No picks recorded yet — this starts filling in the next time Hot Bets runs.
            </p>
          ) : (
            <>
              <Card>
                <CardContent className="p-4 space-y-4">
                  {data.buckets.map(b => <BucketBar key={b.range} bucket={b} />)}
                </CardContent>
              </Card>
              <SliceTable title="Over vs. Under" slices={data.bySide} />
              <SliceTable title="By line movement" slices={data.byLineMove} />
              <SliceTable title="By market" slices={data.byMarket} />
            </>
          )}
        </>
      )}
    </div>
  )
}
