package main

import (
	"context"
	"database/sql"

	"escape.local/nakama-classic/registration"
	"github.com/heroiclabs/nakama-common/runtime"
)

// InitModule is the exported entry point required by the Nakama plugin loader.
func InitModule(ctx context.Context, logger runtime.Logger, db *sql.DB, nk runtime.NakamaModule, initializer runtime.Initializer) error {
	return registration.InitModule(ctx, logger, db, nk, initializer)
}

func main() {}
