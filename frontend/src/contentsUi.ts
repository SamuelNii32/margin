export function contentsUiCopy(hasConfirmedContents: boolean) {
  return hasConfirmedContents
    ? { editorHeading: 'Edit contents', saveAction: 'Save changes' }
    : { editorHeading: 'Review chapters', saveAction: 'Use these chapters' }
}
