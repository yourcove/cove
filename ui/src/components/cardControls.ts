/**
 * Visibility of a control laid over a card. A mouse on a wide screen reveals it by pointing at the card;
 * a touch or narrow screen has no such gesture, so the control is always visible there. The card needs
 * the `group` class. The last class covers a fine pointer that cannot hover, such as a pen.
 */
export const CARD_CONTROL_VISIBILITY =
  "transition-opacity md:pointer-fine:opacity-0 md:pointer-fine:group-hover:opacity-100 md:pointer-fine:group-has-[:focus-visible]:opacity-100 md:pointer-fine:focus-visible:opacity-100 [@media(hover:none)]:opacity-100";
