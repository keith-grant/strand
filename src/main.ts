import {startApp} from './app';
import './style.css';

const app = startApp(document.querySelector<HTMLDivElement>('#app')!);
// The application-test variant observes the real application; normal builds omit this module.
if (import.meta.env.MODE === 'application-test') void import('./testing/observe').then(({installObservation}) => installObservation(app));
