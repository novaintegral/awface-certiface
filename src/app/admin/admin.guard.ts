import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AwfaceService } from '../awface/awface.service';

/** Bloqueia as telas administrativas sem sessão válida (a API também exige o token). */
export const adminGuard: CanActivateFn = () => {
  const awfaceService = inject(AwfaceService);
  return awfaceService.isAdminAuthenticated() ? true : inject(Router).createUrlTree(['/admin']);
};

/** 1.3.0: cadastro (Tenants, usuários) só para ADMIN; supervisores e analistas vão para a Mesa. */
export const adminRoleGuard: CanActivateFn = () => {
  const awfaceService = inject(AwfaceService);
  if (!awfaceService.isAdminAuthenticated()) {
    return inject(Router).createUrlTree(['/admin']);
  }

  return awfaceService.getAdminRole() === 'ADMIN' ? true : inject(Router).createUrlTree(['/admin/review']);
};
