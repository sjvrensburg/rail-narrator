# Demo 3: marking what you hear while it reads. Same paper and start as maths.sh (tools/demo/fetch-paper.sh;
# run maths.sh once with RN_DEMO_KEY first so the maths model's answers are in tools/demo/cache).
# H highlights the sentence being read without stopping; N pauses and takes a note on what was just read;
# Enter saves the note and stays paused, Space reads on; the sidebar's Review notes lists them.
# Times after the click are the reader's own (Maeve, passages 62 to 65 of the paper): passage 62 ends
# 11.0 s after the click, 63 (the equation, in plain words) runs from 11.6 to 22.9, 64 starts at 23.4.
# N is pressed in the silence after 63 (the reader takes it as a note on what just ended). The note goes
# on the lead-in sentence, not the equation: with an interpreted passage the last word followed on the
# page is the lead-in's. The sidebar's Review notes is opened while 64, plain prose, is read: when an
# interpreted passage starts (65), the sidebar turns to Maths review by itself.
# `python3 edit/timeline.py out/<take>` shows whether a new voice or a new answer moved them.
DURATION=${RN_DEMO_DURATION:-50}
NARRATE=no
LOAD_WAIT=${LOAD_WAIT:-30}
SIDEBAR_X=26; SIDEBAR_Y=56
NOTE_AT=${NOTE_AT:-23.15}

take() {
  pause 1
  # Page 4 by the page buttons, not the outline: a heading chosen in the outline leaves a pending start
  # that a later resume from a note went back to (docs/status.md).
  for i in 1 2 3; do click_at 1712 1059 500; pause 0.5; done
  ptr_to 1200 600 500; wheel down ${SCROLL_NOTCHES:-9}; pause 0.8
  step play;       click_at ${START_X:-800} ${START_Y:-692} 800; mark
  ptr_to 1914 760 900
  step listen;     wait_until 9.0
  step highlight;  key h
  wait_until "$NOTE_AT"
  step note;       key n; pause 1.2
  typing "Scaling keeps the softmax from saturating"; pause 1.0
  step save;       key Return; pause 1.5
  step resume;     key space; mark
  wait_until 0.2
  step notes;      click_at $SIDEBAR_X $SIDEBAR_Y 600; pause 0.5
  click_at 100 970 500                             # Review notes, the fourth section
  ptr_to 420 1000 600
  wait_until 6.3; shot notes
  step end
}
