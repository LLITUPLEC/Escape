package classic

import (
	"bufio"
	"encoding/json"
	"os"
	"reflect"
	"testing"
)

type referenceRandom int64

func (r *referenceRandom) Float64() float64 {
	*r = (*r * 48271) % 2147483647
	return float64(*r-1) / 2147483646
}
func (r *referenceRandom) IntN(n int) int { return int(r.Float64() * float64(n)) }

// Generate fresh fixtures with Tools/QA/classic_go_parity.py from repository
// root, then set ESCAPE_CLASSIC_PARITY to its JSONL path before go test.
func TestLuaReplay(t *testing.T) {
	path := os.Getenv("ESCAPE_CLASSIC_PARITY")
	if path == "" {
		t.Skip("set ESCAPE_CLASSIC_PARITY to the live Lua oracle fixture")
	}
	f, err := os.Open(path)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	scan := bufio.NewScanner(f)
	scan.Buffer(make([]byte, 65536), 2097152)
	count := 0
	for scan.Scan() {
		count++
		var test struct {
			Input         Input
			Before, After referenceRandom
			Expected      Result
		}
		if err := json.Unmarshal(scan.Bytes(), &test); err != nil {
			t.Fatal(err)
		}
		r := test.Before
		got, err := Resolve(test.Input, &r, false)
		if err != nil {
			t.Fatalf("case %d: %v", count, err)
		}
		if !reflect.DeepEqual(test.Expected, got) || r != test.After {
			t.Fatalf("case %d mismatch: want %+v rng=%d; got %+v rng=%d", count, test.Expected, test.After, got, r)
		}
		if a := test.Input.Action; a.Kind >= 1 && a.Kind <= 3 {
			test.Input.BoardOnly = true
			r = test.Before
			field, err := Resolve(test.Input, &r, false)
			if err != nil || field.OK != got.OK || field.Reason != got.Reason ||
				field.Lines5 != got.Lines5 || field.Lines6 != got.Lines6 ||
				field.Extra != got.Extra || field.Shuffled != got.Shuffled ||
				!reflect.DeepEqual(field.Board, got.Board) || !reflect.DeepEqual(field.Queues, got.Queues) ||
				!reflect.DeepEqual(field.Frames, got.Frames) || len(field.Waves)*2 != len(got.Frames) {
				t.Fatalf("shared field engine diverged from Lua on case %d: %v", count, err)
			}
			if !field.OK {
				continue
			}
			prior := append([]int(nil), test.Input.Board[top:]...)
			if a.Kind == 1 {
				i, j := a.FromY*width+a.FromX, a.ToY*width+a.ToX
				prior[i], prior[j] = prior[j], prior[i]
			}
			for i, wave := range field.Waves {
				var removed [5]int
				for j, tile := range got.Frames[2*i].Board {
					if tile == 0 {
						removed[prior[j]-1]++
					}
				}
				if removed != wave.Counts {
					t.Fatalf("case %d, cascade %d counted %v, expected %v", count, i, wave.Counts, removed)
				}
				prior = got.Frames[2*i+1].Board
			}
		}
	}
	if err := scan.Err(); err != nil {
		t.Fatal(err)
	}
	if count == 0 {
		t.Fatal("empty oracle")
	}
	t.Logf("%d actions reproduced, including every board, animation and random draw", count)
}

func TestIntersectingSixes(t *testing.T) {
	var b board
	for i := top; i < len(b); i++ {
		b[i] = 1 + (i%width+i/width)%5
	}
	for i := 0; i < width; i++ {
		b[top+width*2+i] = 4
		b[top+i*width+2] = 4
	}
	got := b.matches()
	if got.sixes != 2 || got.fives != 2 {
		t.Fatalf("line counts: %+v", got)
	}
	n := 0
	for i := top; i < len(b); i++ {
		if got.cells&(1<<i) != 0 {
			n++
		}
	}
	if n != 11 {
		t.Fatalf("counted %d unique tiles in a double six", n)
	}
}
