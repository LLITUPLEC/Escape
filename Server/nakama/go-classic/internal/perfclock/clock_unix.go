//go:build !windows

package perfclock

import "time"

type Stamp = time.Time

func Now() Stamp                      { return time.Now() }
func SinceMillis(start Stamp) float64 { return float64(time.Since(start)) / float64(time.Millisecond) }
