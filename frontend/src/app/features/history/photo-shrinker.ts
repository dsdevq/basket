import {Injectable} from '@angular/core';

/** The longest side a receipt photo is sent at: a till receipt stays readable and a phone's photo drops from megabytes to a few hundred kilobytes. */
const LONGEST_SIDE = 1600;
const JPEG_QUALITY = 0.85;

/**
 * Scales a photo down in the browser before it is sent. Redrawing it also drops the photo's own metadata (where and when it was
 * taken). A browser that cannot decode it sends the original.
 */
@Injectable({providedIn: 'root'})
export class PhotoShrinker {
  public async shrink(file: Blob): Promise<Blob> {
    try {
      const bitmap = await createImageBitmap(file);
      const scale = Math.min(1, LONGEST_SIDE / Math.max(bitmap.width, bitmap.height));
      const canvas = document.createElement('canvas');
      canvas.width = Math.round(bitmap.width * scale);
      canvas.height = Math.round(bitmap.height * scale);
      canvas.getContext('2d')?.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
      bitmap.close();
      const shrunk = await new Promise<Blob | null>(resolve => {
        canvas.toBlob(resolve, 'image/jpeg', JPEG_QUALITY);
      });
      return shrunk ?? file;
    } catch {
      return file;
    }
  }
}
