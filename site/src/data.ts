export const DOWNLOAD = 'https://github.com/abd-farith/skyfall/releases/latest/download/Skyfall-Setup.exe';
export const SOURCE = 'https://github.com/abd-farith/skyfall';

export type Kind = 'doc' | 'sheet' | 'slides' | 'image';
export const FOLDERS: { kind: Kind; name: string }[] = [
  { kind: 'doc', name: 'Documents' },
  { kind: 'sheet', name: 'Spreadsheets' },
  { kind: 'slides', name: 'Slides' },
  { kind: 'image', name: 'Images' },
];
export const FILES: { name: string; kind: Kind }[] = [
  { name: 'Q3 budget.xlsx', kind: 'sheet' },
  { name: 'Lease renewal.docx', kind: 'doc' },
  { name: 'Storefront.png', kind: 'image' },
  { name: 'Pitch deck.pptx', kind: 'slides' },
  { name: 'Invoice 0412.pdf', kind: 'doc' },
  { name: 'Staff rota.xlsx', kind: 'sheet' },
  { name: 'Menu photo.jpg', kind: 'image' },
  { name: 'Meeting notes.txt', kind: 'doc' },
];

export const MODES = [
  { id: 'background', name: 'Background', says: 'Works inside the folder while you do something else. Your pointer never moves.' },
  { id: 'drive', name: 'Drive', says: 'Takes the real mouse. Off until you allow it, and it lets go the moment you move yours.' },
  { id: 'guide', name: 'Guide', says: 'Points at what to do next. You do it; it never clicks.' },
  { id: 'dry', name: 'Dry run', says: 'Plans the whole job and shows where it would act. Nothing is touched.' },
] as const;
export type Mode = (typeof MODES)[number]['id'];
