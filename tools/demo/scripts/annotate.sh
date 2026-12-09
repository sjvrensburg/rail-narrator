# Demo 3: marking what you hear while it reads. Same paper and start as maths.sh (tools/demo/fetch-paper.sh;
# run maths.sh once with RN_DEMO_KEY first so the maths model's answers are in tools/demo/cache).
# H highlights the sentence just read without stopping; N pauses and takes a note on it; Enter saves the
# note and stays paused, Space reads on (Ctrl+Enter, "save and read on", stepped back to the section's
# start in a take: see docs/status.md); the sidebar's Review notes lists them.
DURATION=${RN_DEMO_DURATION:-53}
NARRATE=no
LOAD_WAIT=${LOAD_WAIT:-30}
SIDEBAR_X=26; SIDEBAR_Y=56

take() {
  pause 1
  # Page 4 by the page buttons, not the outline: a heading chosen in the outline leaves a pending start
  # that a later resume from a note went back to (docs/status.md).
  for i in 1 2 3; do click_at 1712 1059 500; pause 0.5; done
  ptr_to 1200 600 500; wheel down ${SCROLL_NOTCHES:-9}; pause 0.8
  step play;       click_at ${START_X:-800} ${START_Y:-692} 800
  ptr_to 1500 900 900
  step listen;     pause 9
  step highlight;  key h; pause 0.6; shot highlighted; pause 5
  step highlight2; key h; pause 4
  step note;       key n; pause 1.2; shot note-open
  typing "Scaling keeps the softmax from saturating"; pause 1; shot note-typed
  step save;       key Return; pause 1.5; shot saved
  step resume;     key space; pause 8; shot resumed
  step notes;      click_at $SIDEBAR_X $SIDEBAR_Y 800; pause 0.8
  click_at 100 964 700; pause 1.5; shot notes
  step end
}
