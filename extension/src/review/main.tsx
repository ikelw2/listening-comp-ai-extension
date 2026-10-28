import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { PassageList } from './PassageList';
import { PassageReview } from './PassageReview';
import '../shared/theme.css';
import './review.css';

// review.html lists the passages; review.html?id=<passage id> reviews one.
const id = new URLSearchParams(location.search).get('id');

createRoot(document.getElementById('root')!).render(
  <StrictMode>{id ? <PassageReview id={id} /> : <PassageList />}</StrictMode>,
);
