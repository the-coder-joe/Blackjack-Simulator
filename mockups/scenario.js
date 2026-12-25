// Synthetic count distribution and player edges for the UI mockups.
window.scenario = function (bets, bankroll, pace) {
  const buckets = [
    // True count, frequency, player edge
    ["≤-3", 0.115, -0.0240],
    ["-2",  0.085, -0.0140],
    ["-1",  0.135, -0.0090],
    ["0",   0.330, -0.0040],
    ["+1",  0.115,  0.0015],
    ["+2",  0.073,  0.0070],
    ["+3",  0.050,  0.0125],
    ["+4",  0.034,  0.0180],
    ["+5",  0.023,  0.0235],
    ["≥+6", 0.040,  0.0360],
  ];
  const rows = buckets.map(([label, freq, edge], i) => {
    const bet = Number(bets[i]);
    return { label, freq, edge, bet, win: freq * bet * edge * pace };
  });
  const avg = rows.reduce((sum, r) => sum + r.freq * r.bet, 0);
  const mean = rows.reduce((sum, r) => sum + r.freq * r.bet * r.edge, 0);

  // Independent rounds, with a within-bucket SD of 1.15 initial bets.
  const variance = rows.reduce((sum, r) => sum + r.freq * (
    (1.15 * r.bet) ** 2 + (r.bet * r.edge - mean) ** 2
  ), 0);
  const n0 = mean > 0 ? variance / mean ** 2 : Infinity;
  const risk = bankroll <= 0 ? 1 : variance === 0 ? 0 :
    Math.exp(-2 * Math.max(0, mean) * bankroll / variance);

  // Scale this ramp to full Kelly on $10,000 at 100 rounds per hour.
  const score = 10000 * 100 / n0;
  return {
    rows, win: mean * pace, sd: Math.sqrt(variance * pace), risk, avg,
    edge: avg ? mean / avg : 0, n0, score,
  };
};
