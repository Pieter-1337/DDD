import { definePreset } from '@primeuix/themes';
import base from '@primeuix/themes/aura/base';
import button from '@primeuix/themes/aura/button';
import confirmdialog from '@primeuix/themes/aura/confirmdialog';
import * as cssModule from '@primeuix/themes/aura/css';
import datatable from '@primeuix/themes/aura/datatable';
import datepicker from '@primeuix/themes/aura/datepicker';
import dialog from '@primeuix/themes/aura/dialog';
import inputtext from '@primeuix/themes/aura/inputtext';
import menu from '@primeuix/themes/aura/menu';
import progressspinner from '@primeuix/themes/aura/progressspinner';
import ripple from '@primeuix/themes/aura/ripple';
import select from '@primeuix/themes/aura/select';
import tag from '@primeuix/themes/aura/tag';
import toast from '@primeuix/themes/aura/toast';

// Aura with only the components this app uses, as in the Planner app (keeps the bundle small).
const Aura = {
  ...base,
  components: { button, confirmdialog, datatable, datepicker, dialog, inputtext, menu, progressspinner, ripple, select, tag, toast },
  css: (cssModule as unknown as { default: string }).default,
};

/** Same structure as the Planner preset; Scheduling keeps a clinical blue primary on a neutral slate surface. */
export const SchedulingPreset = definePreset(Aura, {
  semantic: {
    // Shifted one step darker from 500 up, so white text on primary buttons keeps enough contrast.
    primary: {
      50: '{sky.50}',
      100: '{sky.100}',
      200: '{sky.200}',
      300: '{sky.300}',
      400: '{sky.400}',
      500: '{sky.600}',
      600: '{sky.700}',
      700: '{sky.800}',
      800: '{sky.900}',
      900: '{sky.950}',
      950: '{sky.950}',
    },
    colorScheme: {
      light: {
        surface: {
          0: '#FFFFFF',
          50: '{slate.50}',
          100: '{slate.100}',
          200: '{slate.200}',
          300: '{slate.300}',
          400: '{slate.400}',
          500: '{slate.500}',
          600: '{slate.600}',
          700: '{slate.700}',
          800: '{slate.800}',
          900: '{slate.900}',
          950: '{slate.950}',
        },
        primary: {
          color: '{primary.500}',
          contrastColor: '#FFFFFF',
          hoverColor: '{primary.600}',
          activeColor: '{primary.700}',
        },
        highlight: {
          background: '{primary.50}',
          focusBackground: '{primary.100}',
          color: '{primary.700}',
          focusColor: '{primary.800}',
        },
      },
    },
  },
  components: {
    button: { root: { borderRadius: '{border.radius.lg}' } },
    dialog: { root: { borderRadius: '{border.radius.xl}' } },
  },
});
