export function contentsUiCopy(hasConfirmedContents: boolean) {
  return hasConfirmedContents
    ? { editorHeading: 'Edit saved contents', saveAction: 'Save changes' }
    : { editorHeading: 'Review chapters', saveAction: 'Use these chapters' }
}
