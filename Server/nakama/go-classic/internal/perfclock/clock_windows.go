//go:build windows

// Package perfclock measures local stages using a monotonic clock. Windows
// Go 1.25 time.Now reads the shared interrupt time, which can be unchanged
// across an entire move. The Windows performance counter resolves such work.
package perfclock

import (
	"sync"
	"syscall"
	"unsafe"
)

var kernel = syscall.NewLazyDLL("kernel32.dll")
var counter = kernel.NewProc("QueryPerformanceCounter")
var counterFrequency = sync.OnceValue(func() int64 {
	var freq int64
	ok, _, _ := kernel.NewProc("QueryPerformanceFrequency").Call(uintptr(unsafe.Pointer(&freq)))
	if ok == 0 {
		return 0
	}
	return freq
})

type Stamp int64

func Now() Stamp {
	var ticks int64
	counter.Call(uintptr(unsafe.Pointer(&ticks)))
	return Stamp(ticks)
}
func SinceMillis(start Stamp) float64 {
	end := Now()
	freq := counterFrequency()
	if freq <= 0 || start <= 0 || end < start {
		return 0
	}
	return float64(end-start) * 1000 / float64(freq)
}
