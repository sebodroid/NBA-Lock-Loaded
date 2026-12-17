import { useQuery } from '@tanstack/react-query'
import { useParams } from 'react-router-dom'
import { apiClient } from './client'

export interface AccuracyBucket {
  range: string
  graded: number
  hits: number
  hitRatePct: number | null
}

// One slice of graded picks (a market or a side). Profit is in units — 1 unit risked per
// pick — over only the picks whose price is known (`priced`).
export interface AccuracySlice {
  label: string
  graded: number
  hits: number
  hitRatePct: number | null
  priced: number
  units: number
  roiPct: number | null
}

export interface AccuracyResponse {
  totalSnapshots: number
  gradedSnapshots: number
  pendingSnapshots: number
  overallHits: number
  overallHitRatePct: number | null
  buckets: AccuracyBucket[]
  pricedSnapshots: number
  units: number
  roiPct: number | null
  bySide: AccuracySlice[]
  byMarket: AccuracySlice[]
  byLineMove: AccuracySlice[]
  // Closing line value: did the line/price move toward our pick by kickoff?
  beatClose: number
  lostClose: number
  evenClose: number
}

export function useAccuracy() {
  const { sport = 'nba' } = useParams<{ sport: string }>()
  return useQuery({
    queryKey: ['accuracy', sport],
    queryFn: () => apiClient.get<AccuracyResponse>(`/api/${sport}/accuracy`).then(r => r.data),
    staleTime: 5 * 60 * 1000,
  })
}
