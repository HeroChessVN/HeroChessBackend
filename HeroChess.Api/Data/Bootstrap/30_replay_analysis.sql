CREATE TABLE IF NOT EXISTS hero_chess.match_action_analysis (
    match_id uuid NOT NULL,
    sequence_no integer NOT NULL,
    engine_version text NOT NULL,
    analysis_data jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (match_id, sequence_no, engine_version),
    FOREIGN KEY (match_id, sequence_no) REFERENCES hero_chess.match_action(match_id, sequence_no) ON DELETE CASCADE
);
