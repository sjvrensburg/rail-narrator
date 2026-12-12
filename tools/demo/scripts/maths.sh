# Demo 2: maths read in plain words. Attention Is All You Need (Vaswani et al., 2017, arXiv:1706.03762),
# from section 3.2.1, chosen in the outline. tools/demo/fetch-paper.sh gets the PDF.
# Run once with RN_DEMO_KEY=ANTHROPIC_API_KEY to warm the cache (the maths model is asked live), then
# record: every later take reads the answers from tools/demo/cache.
DURATION=${RN_DEMO_DURATION:-60}
NARRATE=no
LOAD_WAIT=${LOAD_WAIT:-30}
PLAY_X=437; PLAY_Y=56; SIDEBAR_X=26; SIDEBAR_Y=56

take() {
  pause 1
  step outline;    click_at $SIDEBAR_X $SIDEBAR_Y 900; pause 1
  click_at 36 226 700; pause 0.8                    # Model Architecture
  click_at 52 290 700; pause 0.8                    # Attention
  step choose;     click_at 160 322 700; pause 1.2  # Scaled Dot-Product Attention
  shot outline-open
  click_at $SIDEBAR_X $SIDEBAR_Y 700; pause 1
  step scroll;     ptr_to 1200 600 700; wheel down ${SCROLL_NOTCHES:-9}; pause 1
  shot scrolled
  step play;       click_at ${START_X:-800} ${START_Y:-692} 900     # a click on a sentence starts reading there
  ptr_to 1914 760 1100
  step reading;    pause $(( DURATION - 18 ))
  step end
}
