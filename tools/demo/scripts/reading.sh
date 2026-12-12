# Demo 1: reading aloud with the passage highlighted and the view following it.
# The reader keeps the line being read at one height (Settings > Reading), so the script never
# scrolls: it presses Play and lets the page move by itself.
# Coordinates are for the 1920x1080 session at UI scale 1.25 (take a --shot-only picture to check them).
DURATION=40
PLAY_X=357; PLAY_Y=56

take() {
  pause 1.5
  step open;          ptr_to 900 420 900; pause 1.5
  step press-play;    click_at $PLAY_X $PLAY_Y 1100; pause 0.5
  step reading;       ptr_to 1914 640 1200; pause 27           # the highlight and the view follow the voice
  step pause;         click_at $PLAY_X $PLAY_Y 1100; pause 2.5   # the button is Pause now
  step end
}
