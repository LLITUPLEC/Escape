// Exchange real server rule requests and a shared deterministic random stream.
package main

import (
	"encoding/json"
	"io"
	"os"

	"escape.local/nakama-classic/classic"
)

type random int64

func (r *random) Float64() float64 {
	*r = (*r * 48271) % 2147483647
	return float64(*r-1) / 2147483646
}
func (r *random) IntN(n int) int { return int(r.Float64() * float64(n)) }

func main() {
	input, output := json.NewDecoder(os.Stdin), json.NewEncoder(os.Stdout)
	for {
		var request struct {
			Input classic.Input
			Seed  random
		}
		if err := input.Decode(&request); err == io.EOF {
			return
		} else if err != nil {
			panic(err)
		}
		reply, err := classic.Resolve(request.Input, &request.Seed, false)
		if err != nil {
			panic(err)
		}
		reply.Engine = "go"
		if err := output.Encode(struct {
			Board classic.Result
			Seed  random
		}{reply, request.Seed}); err != nil {
			panic(err)
		}
	}
}
