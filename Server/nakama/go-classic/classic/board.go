package classic

const (
	width       = 6
	height      = 8
	top         = 2 * width
	queueLength = 10
)

// The backend has two hidden rows followed by the client's six visible rows.
type board [width * height]int

type Random interface {
	IntN(n int) int
	Float64() float64
}

type lines struct {
	cells                 uint64
	fives, sixes          int
	skullLine, fiveSkulls bool
}

// Count each line for achievements, but each cell only once for combat.
func (b *board) matches() lines {
	var result lines
	scan := func(start, stride, end int) {
		for i := start; i < end; {
			tile, j := b[i], i+stride
			for ; j < end && b[j] == tile; j += stride {
			}
			length := (j - i) / stride
			if tile != 0 && length >= 3 {
				if tile == 4 {
					result.skullLine = true
					result.fiveSkulls = result.fiveSkulls || length >= 5
				}
				for k := i; k < j; k += stride {
					result.cells |= 1 << k
				}
				if length >= 5 {
					result.fives++
				}
				if length >= 6 {
					result.sixes++
				}
			}
			i = j
		}
	}
	for y := top; y < len(b); y += width {
		scan(y, 1, y+width)
	}
	for x := 0; x < width; x++ {
		scan(top+x, width, len(b)+x)
	}
	return result
}

func (b *board) lineAt(i int) bool {
	tile := b[i]
	if tile == 0 {
		return false
	}
	for _, d := range []int{1, width} {
		count := 1
		for _, step := range []int{d, -d} {
			for j := i + step; j >= top && j < len(b) && (d == width || j/width == i/width) && b[j] == tile; j += step {
				count++
			}
		}
		if count >= 3 {
			return true
		}
	}
	return false
}

func (b *board) hasSwap() bool {
	existing := b.matches().cells != 0
	for i := top; i < len(b); i++ {
		for _, j := range []int{i + 1, i + width} {
			if j >= len(b) || j == i+1 && i/width != j/width {
				continue
			}
			if !existing && b[i] == b[j] {
				continue
			}
			b[i], b[j] = b[j], b[i]
			ok := b.lineAt(i) || b.lineAt(j) || existing && b.matches().cells != 0
			b[i], b[j] = b[j], b[i]
			if ok {
				return true
			}
		}
	}
	return false
}

func (b *board) shuffle(r Random) bool {
	if b.hasSwap() {
		return false
	}
	shuffle := func(attempts int) bool {
		for n := 0; n < attempts; n++ {
			for i := len(b) - 1; i > top; i-- {
				j := top + r.IntN(i-top+1)
				b[i], b[j] = b[j], b[i]
			}
			if b.matches().cells == 0 && b.hasSwap() {
				return true
			}
		}
		return false
	}
	if shuffle(60) {
		return true
	}
	for n := 0; n < 4; n++ {
		b.regenerateVisible(r)
		if b.hasSwap() || shuffle(30) {
			return true
		}
	}
	return false
}

func (b *board) regenerateVisible(r Random) {
	for i := top; i < len(b); i++ {
		for tries := 1; ; tries++ {
			tile := 1 + r.IntN(5)
			b[i] = tile
			horizontal := i%width >= 2 && b[i-1] == tile && b[i-2] == tile
			vertical := i >= top+2*width && b[i-width] == tile && b[i-2*width] == tile
			if tries >= 20 || !horizontal && !vertical {
				break
			}
		}
	}
}

func (b *board) compact(firstRow int) {
	first := firstRow * width
	for x := 0; x < width; x++ {
		write := len(b) - width + x
		for i := write; i >= first; i -= width {
			if b[i] != 0 {
				b[write] = b[i]
				write -= width
			}
		}
		for i := write; i >= first; i -= width {
			b[i] = 0
		}
	}
}

// Gravity compacts entire columns, then refills row-major, including preview rows.
func (b *board) refill(queues [][]int, r Random) {
	b.compact(0)
	for i := 0; i < len(b); i++ {
		if b[i] != 0 {
			continue
		}
		q := queues[i%width]
		b[i] = q[0]
		copy(q, q[1:])
		q[len(q)-1] = 1 + r.IntN(5)
	}
}

func inside(x, y int) bool { return x >= 0 && x < width && y >= 0 && y < height-2 }

func abilityCells(kind, x, y int) uint64 {
	var cells uint64
	add := func(x, y int) {
		if inside(x, y) {
			cells |= 1 << (top + y*width + x)
		}
	}
	if kind == 2 {
		for d := -2; d <= 2; d++ {
			add(x+d, y)
			add(x, y+d)
		}
	} else {
		for dy := -1; dy <= 1; dy++ {
			for dx := -1; dx <= 1; dx++ {
				add(x+dx, y+dy)
			}
		}
	}
	return cells
}
