# Demo 1: reading aloud with the passage highlighted and the page followed.
# Coordinates are for the 1920x1080 session at UI scale 1.25 (take a --shot-only picture to check them).
DURATION=42
PLAY_X=357;   PLAY_Y=56
FOLLOW_X=866; FOLLOW_Y=56

take() {
  pause 1.5
  step open;            ptr_to 900 420 900; pause 1.5
  step press-play;      click_at $PLAY_X $PLAY_Y 1100; pause 0.5
  step reading;         ptr_to 1500 620 1200; pause 11          # let it read: highlight and camera follow
  step browse-away;     ptr_to 1100 650 800; wheel down 4; pause 3   # reader scrolls: following pauses
  step follow-back;     click_at $FOLLOW_X $FOLLOW_Y 1000; pause 0.5 # Follow brings the camera back
  step reading-again;   ptr_to 1500 700 900; pause 12
  step pause;           click_at $PLAY_X $PLAY_Y 1100; pause 2.5      # the button is Pause now
  step end
}
